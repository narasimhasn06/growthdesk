using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Payments;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.WarRoom;

/// Day 36: finds what broke in the last 24 hours and isn't in an incident yet, adds it to the open incident for its cause or opens
/// one, and tells the team once for each incident. It reads what the other parts have stored, so none of them has to know about
/// incidents, and a restart loses nothing. The caller sets the workspace.
public sealed class IncidentWatcher(CrmDb db, ITeamAlerts alerts, IConfiguration config, TimeProvider clock, ILogger<IncidentWatcher> log)
{
    private const int Most = 500;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// Returns how many incidents were opened.
    public async Task<int> WatchAsync(Workspace ws, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = Now;
        var found = await NewFailuresAsync(now, ct);
        if (found.Count == 0) return 0;
        var open = await db.Incidents.Where(i => i.Status == IncidentStatus.Open && i.Key != "").ToDictionaryAsync(i => i.Key, ct);
        var opened = 0;
        foreach (var group in IncidentRules.Relevant(found, open.Keys.ToHashSet(), now).GroupBy(f => f.Key))
        {
            if (!open.TryGetValue(group.Key, out var incident))
            {
                incident = new Incident { Key = group.Key, Title = CommerceRules.Cut(group.First().Title, IncidentRules.MaxTitle), OpenedAt = now, OpenedBy = IncidentRules.System };
                db.Incidents.Add(incident);
                opened++;
            }
            incident.Failures += group.Count();
            var newest = group.Max(f => f.At);
            if (newest > incident.LastAt) incident.LastAt = newest;
            db.IncidentFailures.AddRange(group.Select(f => new IncidentFailure
            {
                IncidentId = incident.Id, Kind = f.Kind, RefId = f.RefId, At = f.At, What = CommerceRules.Cut(f.What, 200),
            }));
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();   // another pass was faster; the next one sees what is left
            return 0;
        }
        if (opened > 0) log.LogWarning("War room: {Count} incident(s) opened in {Workspace}", opened, ws.Slug);
        return opened;
    }

    private async Task<List<Found>> NewFailuresAsync(DateTime now, CancellationToken ct)
    {
        var since = now - IncidentRules.Lookback;
        var all = new List<Found>();
        all.AddRange((await db.CommerceEvents.AsNoTracking().Where(e => e.Status == CommerceEventStatus.Dead && e.FailedAt >= since)
                .OrderByDescending(e => e.FailedAt).Take(Most).Select(e => new { e.Id, e.Source, e.Topic, e.ResourceId, At = e.FailedAt!.Value }).ToListAsync(ct))
            .Select(e => new Found(PauseRules.QueueOf(e.Source), IncidentRules.TitleOf(PauseRules.QueueOf(e.Source)), FailureKinds.Delivery, e.Id.ToString(), e.At,
                $"{e.Topic} {e.ResourceId}".Trim())));
        all.AddRange((await db.AccessGrants.AsNoTracking().Where(g => g.ProviderState == "Failed" && (g.RevokedAt ?? g.GrantedAt) >= since)
                .OrderByDescending(g => g.RevokedAt ?? g.GrantedAt).Take(Most).ToListAsync(ct))
            .Select(g => new Found(IncidentRules.Access, IncidentRules.TitleOf(IncidentRules.Access), FailureKinds.Access, g.Id.ToString(), g.RevokedAt ?? g.GrantedAt,
                ReplayService.Describe(g))));
        all.AddRange((await (from e in db.JourneyEvents.AsNoTracking()
                             join j in db.Journeys.AsNoTracking() on e.JourneyId equals j.Id
                             where e.Outcome == "Failed" && e.At >= since
                             orderby e.Id descending
                             select new { e.Id, e.At, e.Step, j.Name }).Take(Most).ToListAsync(ct))
            .Select(e => new Found(IncidentRules.Alerts, IncidentRules.TitleOf(IncidentRules.Alerts), FailureKinds.Alert, e.Id.ToString(), e.At, $"{e.Name}, step {e.Step}")));
        all.AddRange((await db.Outbound.AsNoTracking().Where(m => m.Status == OutboundStatus.Failed && m.DoneAt >= since)
                .OrderByDescending(m => m.DoneAt).Take(Most).Select(m => new { m.Id, m.Channel, m.Outcome, At = m.DoneAt!.Value }).ToListAsync(ct))
            .Select(m => new Found(IncidentRules.Messages, IncidentRules.TitleOf(IncidentRules.Messages), FailureKinds.Message, m.Id.ToString(), m.At, $"{m.Channel}: {m.Outcome}")));
        var longAgo = now - IncidentRules.LongPause;
        all.AddRange((await db.Pauses.AsNoTracking().Where(p => p.ResumedAt == null && p.PausedAt <= longAgo).ToListAsync(ct))
            .Select(p => new Found(IncidentRules.PausePrefix + p.Key, $"{p.Name}: paused for more than a day", FailureKinds.Pause, p.Id.ToString(), p.PausedAt,
                $"Paused by {p.PausedBy}: {p.Reason}")));
        if (all.Count == 0) return all;

        var ids = all.Select(f => f.RefId).Distinct().ToList();
        var known = (await db.IncidentFailures.AsNoTracking().Where(f => ids.Contains(f.RefId)).Select(f => new { f.Kind, f.RefId, f.At }).ToListAsync(ct))
            .Select(f => (f.Kind, f.RefId, f.At)).ToHashSet();
        return all.Where(f => !known.Contains((f.Kind, f.RefId, f.At))).ToList();
    }

    /// One message for each incident that GrowthDesk opened. Claimed first, so two instances don't both send it; tried three times.
    public async Task<int> AlertAsync(Workspace ws, CancellationToken ct)
    {
        var (now, sent) = (Now, 0);
        var (since, stale) = (now - IncidentRules.Lookback, now - IncidentRules.Lease);
        var waiting = await db.Incidents.AsNoTracking().Where(i => i.Status == IncidentStatus.Open && i.Key != "" && i.AlertedAt == null
                && i.AlertTries < IncidentRules.MaxAlertTries && i.OpenedAt >= since && (i.AlertClaimedAt == null || i.AlertClaimedAt <= stale))
            .OrderBy(i => i.OpenedAt).ToListAsync(ct);
        foreach (var i in waiting)
        {
            var claimed = await db.Incidents.Where(x => x.Id == i.Id && x.AlertedAt == null && x.AlertTries == i.AlertTries)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.AlertTries, x => x.AlertTries + 1).SetProperty(x => x.AlertClaimedAt, now), ct);
            if (claimed == 0) continue;
            var (text, subject, body) = IncidentRules.Alert(ws.Name, i, (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/'));
            var result = await alerts.SendAsync(text, subject, body, ct);
            var outcome = BriefingRules.Outcome(result);
            var note = InboxText.Cut(outcome == BriefingStatus.Nowhere ? "Nobody was told: no place for alerts is set up." : result.Summary, 200);
            var at = outcome == BriefingStatus.Failed ? (DateTime?)null : now;
            await db.Incidents.Where(x => x.Id == i.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.AlertedAt, at).SetProperty(x => x.AlertNote, note), CancellationToken.None);
            if (outcome == BriefingStatus.Sent) sent++;
        }
        return sent;
    }
}

/// Wakes the watcher, so the sample failure shows up at once.
public sealed class WarRoomSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Poke()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* already awake */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _wake.WaitAsync(timeout, ct);
}

/// One look at every workspace. An error in one doesn't stop the others.
public sealed class WarRoomPasses(IServiceScopeFactory scopes, ILogger<WarRoomPasses> log)
{
    public async Task RunAsync(CancellationToken ct)
    {
        List<Workspace> all;
        await using (var scope = scopes.CreateAsyncScope())
            all = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().OrderBy(w => w.Slug).ToListAsync(ct);
        foreach (var ws in all)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
                var watcher = scope.ServiceProvider.GetRequiredService<IncidentWatcher>();
                await watcher.WatchAsync(ws, ct);
                await watcher.AlertAsync(ws, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("War room pass for {Workspace} failed: {Reason}", ws.Slug, ex.Message);
            }
        }
    }
}

/// Looks every WarRoom:PollSeconds (60 by default) and when poked; 0 switches it off, as in the tests.
public sealed class WarRoomWorker(WarRoomPasses passes, WarRoomSignal signal, IConfiguration config, ILogger<WarRoomWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("WarRoom:PollSeconds", 60);
        if (seconds <= 0) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await passes.RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("War room pass failed: {Reason}", ex.Message);
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(seconds), ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
