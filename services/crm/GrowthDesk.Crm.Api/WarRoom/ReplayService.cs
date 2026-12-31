using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Journeys;
using GrowthDesk.Crm.Api.Payments;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.WarRoom;

/// One thing that failed and can be replayed. Kind: "store", "payments" (deliveries that came in), "access", "alerts" (what GrowthDesk
/// could not hand over). Status: "Failed" (a delivery that is tried again at NextAt) or "Dead" (it waits for a person).
public sealed record FailedRow(string Kind, string Id, string What, string Status, string? Reason, int Attempts, DateTime At, DateTime? NextAt, bool Sample);
public sealed record ReplayResult(int Done, int Failed, string Message);

/// Day 36: tries failed work again, never twice at once.
/// - A delivery goes back into its queue, by one conditional update: the second press of a double click changes nothing. The queue's
///   handlers check what is recorded already, so an order, refund or payment counts once however often it is applied.
/// - An access change or a journey alert is sent again while its row is locked: another replay of the same row finds it locked, or
///   finds it done. Both carry the delivery id of the first try, so a receiver can tell a repeat.
/// The caller sets the workspace.
public sealed class ReplayService(CrmDb db, WorkspaceAccess access, AccessKeeper keeper, IJourneyNotifier notifier, CommerceSignal signal,
    IConfiguration config, TimeProvider clock)
{
    public const string Access = "access", Alerts = "alerts";
    public static readonly string[] Kinds = [PauseRules.Store, PauseRules.Payments, Access, Alerts];
    public const int MaxAtOnce = 25;     // hand-overs can take ten seconds each, and a person is waiting
    public static readonly TimeSpan AlertsFor = TimeSpan.FromDays(7);

    public static string SourceOf(string kind) => kind == PauseRules.Payments ? PaymentRules.Razorpay : CommerceRules.Shopify;

    // ---- what failed ----

    public async Task<List<FailedRow>> ListAsync(CancellationToken ct, int take = 100)
    {
        var events = await db.CommerceEvents.AsNoTracking()
            .Where(e => e.Status == CommerceEventStatus.Dead || e.Status == CommerceEventStatus.Failed)
            .OrderBy(e => e.Status).ThenByDescending(e => e.FailedAt ?? e.ReceivedAt).Take(take)
            .Select(e => new { e.Id, e.Source, e.Topic, e.ResourceId, e.Status, e.Note, e.Attempts, At = e.FailedAt ?? e.ReceivedAt, e.NextAttemptAt, e.Sample })
            .ToListAsync(ct);
        var rows = events.Select(e => new FailedRow(PauseRules.QueueOf(e.Source), e.Id.ToString(),
            e.ResourceId is null ? e.Topic : $"{e.Topic} {e.ResourceId}", e.Status.ToString(), e.Note, e.Attempts, e.At,
            e.Status == CommerceEventStatus.Failed ? e.NextAttemptAt : null, e.Sample)).ToList();

        var grants = await db.AccessGrants.AsNoTracking().Where(g => g.ProviderState == "Failed")
            .OrderByDescending(g => g.RevokedAt ?? g.GrantedAt).Take(take).ToListAsync(ct);
        rows.AddRange(grants.Select(g => new FailedRow(Access, g.Id.ToString(), Describe(g), "Dead", g.ProviderNote, 1, g.RevokedAt ?? g.GrantedAt, null, g.Sample)));

        var since = clock.GetUtcNow().UtcDateTime - AlertsFor;
        var alerts = await (from e in db.JourneyEvents.AsNoTracking()
                            join j in db.Journeys.AsNoTracking() on e.JourneyId equals j.Id
                            where e.Outcome == "Failed" && e.At >= since
                            orderby e.Id descending
                            select new { e.Id, j.Name, e.Step, e.Detail, e.At }).Take(take).ToListAsync(ct);
        rows.AddRange(alerts.Select(a => new FailedRow(Alerts, a.Id.ToString(), $"{a.Name}, step {a.Step}", "Dead", a.Detail, 1, a.At, null, false)));
        return rows.OrderBy(r => r.Status == "Failed").ThenByDescending(r => r.At).ToList();
    }

    public static string Describe(AccessGrant g) => $"{(g.Status == GrantStatus.Revoked ? "access.revoked" : "access.granted")} for {g.OfferName}";

    // ---- again ----

    /// One (id) or everything that failed of one kind.
    public async Task<ReplayResult> ReplayAsync(string? kind, string? id, string by, CancellationToken ct)
    {
        kind = kind?.Trim().ToLowerInvariant() ?? "";
        if (!Kinds.Contains(kind)) throw new WarRoomRefused(400, $"Choose one of: {string.Join(", ", Kinds)}.", "kind");
        if (kind is PauseRules.Store or PauseRules.Payments) return await DeliveriesAsync(kind, id, by, ct);

        List<string> ids;
        if (id is not null) ids = [id];
        else ids = (await ListAsync(ct)).Where(r => r.Kind == kind).OrderBy(r => r.At).Select(r => r.Id).Take(MaxAtOnce).ToList();
        if (ids.Count == 0) throw new WarRoomRefused(409, "Nothing of this kind has failed.");
        int done = 0, failed = 0;
        string? last = null;
        foreach (var one in ids)
        {
            db.ChangeTracker.Clear();
            try
            {
                var (ok, note) = kind == Access ? await AccessAsync(one, ct) : await AlertAsync(one, by, ct);
                if (ok) done++;
                else (failed, last) = (failed + 1, note);
            }
            catch (WarRoomRefused) when (id is null) { failed++; }   // one that can't be replayed doesn't stop the others
        }
        if (id is not null) return new(done, failed, done == 1 ? "Handed over." : $"It failed again: {last}");
        return new(done, failed, $"{done} handed over{(failed > 0 ? $", {failed} not: {last ?? "they can't be replayed any more"}" : "")}.");
    }

    private async Task<ReplayResult> DeliveriesAsync(string kind, string? id, string by, CancellationToken ct)
    {
        var source = SourceOf(kind);
        var failed = db.CommerceEvents.Where(e => e.Source == source && (e.Status == CommerceEventStatus.Failed || e.Status == CommerceEventStatus.Dead));
        if (id is not null)
        {
            if (!Guid.TryParse(id, out var guid) || !await db.CommerceEvents.AnyAsync(e => e.Id == guid && e.Source == source, ct)) throw new WarRoomRefused(404, "Delivery not found.");
            failed = failed.Where(e => e.Id == guid);
        }
        var n = await RequeueAsync(failed, by, clock.GetUtcNow().UtcDateTime, ct);
        if (n == 0) throw new WarRoomRefused(409, id is null ? "No delivery of this kind has failed." : "This delivery isn't failed any more, so it was not replayed again.");
        signal.Poke();
        var paused = await db.Workspaces.AnyAsync(w => w.Id == access.WorkspaceId && w.Paused.Contains(kind), ct);
        return new(n, 0, $"{n} {(n == 1 ? "delivery is" : "deliveries are")} back in the queue" +
            (paused ? "; the replay waits until the webhooks are resumed." : ", and applied within seconds."));
    }

    /// Back to Pending with a fresh round of tries, only if it is still failed at that moment.
    public static Task<int> RequeueAsync(IQueryable<CommerceEvent> failed, string by, DateTime now, CancellationToken ct)
    {
        var head = $"Retry asked by {CommerceRules.Cut(by, 80)}. Last error: ";
        return failed.ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, CommerceEventStatus.Pending).SetProperty(e => e.Attempts, 0)
            .SetProperty(e => e.NextAttemptAt, now)
            .SetProperty(e => e.Note, e => (head + (e.Note ?? "")).Substring(0, 500)), ct);
    }

    private const string Busy = "Someone is replaying this right now, or it isn't failed any more.";

    /// The grant's state as it is now: access that was revoked since is told as revoked.
    private async Task<(bool Ok, string? Note)> AccessAsync(string id, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var guid) || !await db.AccessGrants.AnyAsync(g => g.Id == guid, ct)) throw new WarRoomRefused(404, "Access change not found.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var grant = (await db.AccessGrants.FromSql($"SELECT * FROM crm.access_grants WHERE \"Id\" = {guid} AND \"ProviderState\" = 'Failed' FOR UPDATE SKIP LOCKED")
            .IgnoreQueryFilters().ToListAsync(ct)).SingleOrDefault() ?? throw new WarRoomRefused(409, Busy);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        await keeper.SyncAsync(ws, grant, ct);
        await db.SaveChangesAsync(CancellationToken.None);   // it is out: keep that, also when the person has left
        await tx.CommitAsync(CancellationToken.None);
        return (grant.ProviderState == "Synced", grant.ProviderNote);
    }

    private async Task<(bool Ok, string? Note)> AlertAsync(string id, string by, CancellationToken ct)
    {
        if (!long.TryParse(id, out var number) || !await db.JourneyEvents.AnyAsync(e => e.Id == number, ct)) throw new WarRoomRefused(404, "Alert not found.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ev = (await db.JourneyEvents.FromSql($"SELECT * FROM crm.journey_events WHERE \"Id\" = {number} AND \"Outcome\" = 'Failed' FOR UPDATE SKIP LOCKED")
            .IgnoreQueryFilters().ToListAsync(ct)).SingleOrDefault() ?? throw new WarRoomRefused(409, Busy);
        var enrollment = await db.JourneyEnrollments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == ev.EnrollmentId, ct);
        var journey = await db.Journeys.AsNoTracking().Include(j => j.Steps).FirstOrDefaultAsync(j => j.Id == ev.JourneyId, ct);
        var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == ev.ContactId, ct);
        var step = journey?.Steps.OrderBy(s => s.Position).ElementAtOrDefault(ev.Step - 1);
        if (enrollment is null || contact is null || step is not { Action: JourneyAction.NotifyTeam })
            throw new WarRoomRefused(409, "The contact is gone or the journey was changed since, so this alert can't be sent again.");
        var lead = enrollment.LeadId is { } leadId ? await db.Leads.AsNoTracking().Include(l => l.Stage).FirstOrDefaultAsync(l => l.Id == leadId, ct) : null;
        var ownerId = lead?.AssignedMemberId ?? contact.OwnerMemberId;
        var owner = ownerId is null ? null : await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.Id == ownerId, ct);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var context = new JourneyContext(contact.FirstName, contact.LastName, ws.Name, JourneyRules.OwnerName(owner?.DisplayName), lead?.Title ?? "",
            lead?.Stage?.Name ?? "", ws.ReviewUrl);
        var (outcome, detail) = await notifier.NotifyAsync(JourneyNotice.For(ws, journey!, step, ev.Step, context, contact, lead, owner, enrollment.Id, config), ct);
        // "Skipped": the automation's address was taken out since; the alert stays failed
        if (outcome == "Notified") (ev.Outcome, ev.Detail) = (outcome, CommerceRules.Cut($"Replayed by {by}. {detail}", 300));
        else ev.Detail = CommerceRules.Cut(detail, 300);
        await db.SaveChangesAsync(CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        return (outcome == "Notified", detail);
    }
}
