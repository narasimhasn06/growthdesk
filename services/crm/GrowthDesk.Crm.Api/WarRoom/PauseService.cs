using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Payments;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.WarRoom;

/// A request the war room refuses, with the reason for the person who asked.
public sealed class WarRoomRefused(int status, string message, string? onField = null) : Exception(message)
{
    public int Status => status;
    public string? Field => onField;
}

/// State: "Running", "Paused" or "Off" (switched off in its own settings). Waiting: deliveries or people held by the pause.
public sealed record AutomationRow(string Key, string Name, string Kind, string State, string Page, string WhilePaused, string OnResume,
    DateTime? PausedAt, string? PausedBy, string? Reason, int Waiting);

/// Day 36: pauses and resumes one automation. The workspace row is locked for both, so two people who press at the same moment
/// follow each other: the second one is told that it is done already. The caller sets the workspace.
public sealed class PauseService(CrmDb db, WorkspaceAccess access, InboxService inbox, IConfiguration config, TimeProvider clock,
    CommerceSignal commerce, OutboxSignal outbox)
{
    public async Task<List<AutomationRow>> ListAsync(CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var open = await db.Pauses.AsNoTracking().Where(p => p.ResumedAt == null).ToDictionaryAsync(p => p.Key, ct);
        var journeys = await db.Journeys.AsNoTracking().Where(j => j.Active || j.PausedAt != null).OrderBy(j => j.CreatedAt).ToListAsync(ct);
        var hasPayments = !string.IsNullOrEmpty(config[PaymentRules.WebhookSecretKey(ws.Slug)]) || await db.AccessOffers.AnyAsync(ct);
        var pending = await db.CommerceEvents.AsNoTracking()
            .Where(e => e.Status == CommerceEventStatus.Pending || e.Status == CommerceEventStatus.Failed)
            .GroupBy(e => e.Source).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var held = await db.JourneyEnrollments.AsNoTracking()
            .Where(e => e.Status == EnrollmentStatus.Active && db.Journeys.Any(j => j.Id == e.JourneyId && j.PausedAt != null))
            .GroupBy(e => e.JourneyId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);

        AutomationRow Row(AutomationInfo a, bool on, bool paused, int waiting)
        {
            var p = paused ? open.GetValueOrDefault(a.Key) : null;
            return new(a.Key, a.Name, a.Kind.ToString(), paused ? "Paused" : on ? "Running" : "Off", a.Page, a.WhilePaused, a.OnResume,
                p?.PausedAt, p?.PausedBy, p?.Reason, paused ? waiting : 0);
        }

        var rows = PauseRules.Fixed.Select(a => Row(a, PauseRules.IsOn(a.Key, ws, hasPayments), ws.IsPaused(a.Key), a.Key switch
        {
            PauseRules.Store => pending.GetValueOrDefault(CommerceRules.Shopify),
            PauseRules.Payments => pending.GetValueOrDefault(PaymentRules.Razorpay),
            _ => 0,
        })).ToList();
        rows.InsertRange(2, journeys.Select(j => Row(PauseRules.ForJourney(j), j.Active, j.PausedAt is not null, held.GetValueOrDefault(j.Id))));
        return rows;
    }

    public async Task<AutomationRow> PauseAsync(string? key, string? reason, string by, CancellationToken ct)
    {
        if (PauseRules.CheckReason(reason) is { } problem) throw new WarRoomRefused(400, problem, "reason");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ws = await LockAsync(ct);
        var row = await FindAsync(key, ct);
        if (row.State == "Paused") throw new WarRoomRefused(409, $"{row.Name} is paused already.");
        if (row.State == "Off") throw new WarRoomRefused(409, $"{row.Name} is switched off in its own settings, so there is nothing to pause.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (PauseRules.JourneyId(row.Key) is { } journeyId) (await db.Journeys.SingleAsync(j => j.Id == journeyId, ct)).PausedAt = now;
        else ws.Paused = [.. ws.Paused, row.Key];
        db.Pauses.Add(new AutomationPause
        {
            Key = row.Key, Name = CommerceRules.Cut(row.Name, 120), PausedAt = now, PausedBy = CommerceRules.Cut(by, 120), Reason = reason!.Trim(),
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await FindAsync(row.Key, ct);
    }

    /// Returns the automation and what became of what had waited.
    public async Task<(AutomationRow Row, string Outcome)> ResumeAsync(string? key, string by, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ws = await LockAsync(ct);
        var row = await FindAsync(key, ct);
        if (row.State != "Paused") throw new WarRoomRefused(409, $"{row.Name} isn't paused.");
        var now = clock.GetUtcNow().UtcDateTime;
        string outcome;
        if (PauseRules.JourneyId(row.Key) is { } journeyId) outcome = await ResumeJourneyAsync(ws, journeyId, now, ct);
        else
        {
            ws.Paused = [.. ws.Paused.Where(k => k != row.Key)];
            outcome = row.Kind != nameof(PauseKind.Kept) ? row.OnResume
                : row.Waiting == 0 ? "Nothing had arrived meanwhile."
                : $"{row.Waiting} {(row.Waiting == 1 ? "delivery is" : "deliveries are")} being applied, oldest first.";
        }
        var pause = await db.Pauses.SingleOrDefaultAsync(p => p.Key == row.Key && p.ResumedAt == null, ct);
        if (pause is not null) (pause.ResumedAt, pause.ResumedBy, pause.Outcome) = (now, CommerceRules.Cut(by, 120), CommerceRules.Cut(outcome, 300));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (row.Kind == nameof(PauseKind.Kept)) commerce.Poke();
        if (row.Kind == nameof(PauseKind.Held)) outbox.Wake();
        return (await FindAsync(row.Key, ct), outcome);
    }

    private async Task<string> ResumeJourneyAsync(Workspace ws, Guid id, DateTime now, CancellationToken ct)
    {
        var journey = await db.Journeys.SingleAsync(j => j.Id == id, ct);
        var pausedAt = journey.PausedAt ?? now;
        var zone = BookingRules.Zone(ws);
        DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        var today = Day(now);
        int goOn = 0, leftOut = 0, messages = 0;
        foreach (var e in await db.JourneyEnrollments.Where(e => e.JourneyId == id && e.Status == EnrollmentStatus.Active).ToListAsync(ct))
        {
            if (PauseRules.NextAtOnResume(e.NextAt, e.NextStep, e.StartedAt, pausedAt, now, journey.Trigger == JourneyTrigger.Birthday,
                    Day(e.StartedAt), today) is { } next)
            {
                e.NextAt = next;
                goOn++;
                continue;
            }
            const string why = "The journey was paused, and the first message would have been too late.";
            (e.Status, e.EndedAt, e.EndReason) = (EnrollmentStatus.Stopped, now, why);
            db.JourneyEvents.Add(new JourneyEvent { JourneyId = id, EnrollmentId = e.Id, ContactId = e.ContactId, Step = 1, At = now, Outcome = "Stopped", Detail = why });
            leftOut++;
        }
        // messages the journey had written already, held in the outbox since
        var late = now - PauseRules.TooLate;
        foreach (var m in await db.Outbound.Where(m => (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred) && m.NotBefore < late
                     && db.JourneyEnrollments.Any(e => e.Id == m.JourneyEnrollmentId && e.JourneyId == id)).ToListAsync(ct))
        {
            (m.Status, m.DoneAt, m.Outcome) = (OutboundStatus.Blocked, now, "Not sent: the journey was paused and the message would be over a day late.");
            await inbox.SyncAsync(m, await db.Contacts.FirstOrDefaultAsync(c => c.Id == m.ContactId, ct), ct);
            messages++;
        }
        journey.PausedAt = null;
        var text = goOn == 0 ? "Nobody was waiting." : $"{goOn} {(goOn == 1 ? "person goes" : "people go")} on where they stopped.";
        if (leftOut > 0) text += $" {leftOut} left out: their first message would have been too late.";
        if (messages > 0) text += $" {messages} waiting {(messages == 1 ? "message was" : "messages were")} over a day late and not sent.";
        return text;
    }

    private async Task<Workspace> LockAsync(CancellationToken ct)
    {
        var id = access.WorkspaceId;
        var ws = (await db.Workspaces.FromSql($"SELECT * FROM crm.workspaces WHERE \"Id\" = {id} FOR UPDATE").ToListAsync(ct)).Single();
        await db.Entry(ws).ReloadAsync(ct);   // as it is under the lock, also if this context had read it before
        return ws;
    }

    private async Task<AutomationRow> FindAsync(string? key, CancellationToken ct) =>
        (await ListAsync(ct)).FirstOrDefault(a => a.Key == key?.Trim()) ?? throw new WarRoomRefused(404, "Automation not found.");
}
