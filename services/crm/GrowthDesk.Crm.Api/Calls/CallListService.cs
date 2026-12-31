using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using GrowthDesk.Crm.Api.WarRoom;

namespace GrowthDesk.Crm.Api.Calls;

public sealed record CallListSent(int Rows, string Telegram, string Email, DateOnly Day);

/// Day 14: who the team should call today, most urgent first (CallListRules). Built from the same queries as the screens,
/// so a seat sees only its own contacts. "Reached" means a person on the team got back to them after the reason arose:
/// a reply in the inbox from a team member, an approved follow-up draft, an answered call to the workspace's number, or
/// "Done" pressed on the call.
public sealed class CallListService(CrmDb db, ITeamAlerts alerts, TimeProvider clock, IConfiguration config, ILogger<CallListService> log)
{
    public async Task<List<CallListRow>> BuildAsync(Workspace ws, int take, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now.AddDays(-14);
        // a reply is signed with the member's name or, when the sign-in carries none, their email
        var members = (await db.Members.AsNoTracking().Select(m => new { m.DisplayName, m.Email }).ToListAsync(ct))
            .SelectMany(m => new[] { m.DisplayName, m.Email }).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();

        var replied = await db.InboxMessages.AsNoTracking()
            .Where(m => m.Direction == MessageDirection.Out && m.At >= since && members.Contains(m.By))
            .GroupBy(m => m.ContactId).Select(g => new { g.Key, At = g.Max(m => m.At) }).ToListAsync(ct);
        var answered = await db.Calls.AsNoTracking()
            .Where(c => c.ContactId != null && c.Outcome == CallOutcome.Answered && c.Agent == null && c.At >= since)
            .GroupBy(c => c.ContactId!.Value).Select(g => new { g.Key, At = g.Max(c => c.At) }).ToListAsync(ct);
        var reached = replied.Concat(answered).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Max(x => x.At));
        bool ReachedAfter(Guid contact, DateTime at) => reached.TryGetValue(contact, out var r) && r > at;

        var signals = new List<CallListSignal>();

        // voice-agent calls waiting for the team
        var waiting = await db.Calls.AsNoTracking()
            .Where(c => c.FollowUp && c.FollowedUpAt == null && c.ContactId != null && c.At >= since && db.Contacts.Any(x => x.Id == c.ContactId))
            .Select(c => new
            {
                Contact = c.ContactId!.Value, c.At, c.Summary, c.Timeframe, c.Interest, c.Actions,
                Sent = db.ReplyDrafts.Any(d => d.Id == c.DraftId && (d.Status == DraftStatus.Approved || d.Status == DraftStatus.Edited)),
            }).ToListAsync(ct);
        foreach (var c in waiting.Where(c => !c.Sent && !ReachedAfter(c.Contact, c.At)))
            signals.Add(new(c.Contact, CallListKind.CallBack, $"Called the voice agent {SendPolicy.Ago(now - c.At)}: {(c.Actions.Count > 0 ? c.Actions[0] : "call back")}",
                c.At, c.Timeframe, c.Summary, c.Interest switch { CallInterest.High => 15, CallInterest.Medium => 5, _ => 0 }));

        // missed calls nobody returned
        var weekAgo = now.AddDays(-7);
        var missed = await db.Calls.AsNoTracking()
            .Where(c => c.Outcome == CallOutcome.Missed && c.ContactId != null && c.At >= weekAgo && db.Contacts.Any(x => x.Id == c.ContactId))
            .Select(c => new { Contact = c.ContactId!.Value, c.At }).ToListAsync(ct);
        foreach (var m in missed.Where(m => !ReachedAfter(m.Contact, m.At)))
            signals.Add(new(m.Contact, CallListKind.MissedCall, $"Missed call {SendPolicy.Ago(now - m.At)}", m.At, null, null));

        // open leads: hot, warm, and what the AI texter learned
        var leadSince = now.AddDays(-60);
        var leads = await db.Leads.AsNoTracking()
            .Where(l => l.Stage!.Kind == StageKind.Open && (l.CreatedAt >= leadSince || l.QualifyAt >= leadSince))
            .Select(l => new { l.ContactId, l.Title, l.Temperature, l.Qualify, l.QualifyAt, l.QualifyReason, l.Timeframe, l.CreatedAt })
            .ToListAsync(ct);
        foreach (var l in leads)
        {
            var at = l.QualifyAt ?? l.CreatedAt;
            if (l.Qualify == QualifyStatus.HandedOver && l.QualifyReason != TexterHandedBack && !ReachedAfter(l.ContactId, at))
                signals.Add(new(l.ContactId, CallListKind.HandedOver, $"The AI texter handed over: {l.QualifyReason ?? "needs a person"}", at,
                    l.Timeframe, l.Title));
            else if (l.Qualify == QualifyStatus.Qualified)
                signals.Add(new(l.ContactId, CallListKind.Qualified, "Qualified by the AI texter", at, l.Timeframe, l.Title));
            if (l.Temperature == Temperature.Hot)
                signals.Add(new(l.ContactId, CallListKind.HotLead, $"Hot lead: {l.Title}", l.CreatedAt, l.Timeframe, l.Title));
            else if (l.Temperature == Temperature.Warm)
                signals.Add(new(l.ContactId, CallListKind.WarmLead, $"Warm lead: {l.Title}", l.CreatedAt, l.Timeframe, l.Title));
        }

        // valuations in the next day and a half
        var soon = now.AddHours(36);
        var visits = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Booked && b.StartsAt > now && b.StartsAt <= soon && db.Contacts.Any(x => x.Id == b.ContactId))
            .Select(b => new { b.ContactId, b.Title, b.StartsAt, b.Notes }).ToListAsync(ct);
        foreach (var v in visits)
            signals.Add(new(v.ContactId, CallListKind.BookingSoon, $"{v.Title} {BookingRules.Speak(ws, v.StartsAt)}: confirm the visit",
                now, null, v.Notes));

        var ids = signals.Select(s => s.ContactId).Distinct().ToList();
        var people = await db.Contacts.AsNoTracking().Where(c => ids.Contains(c.Id) && c.OptedOutAt == null)
            .ToDictionaryAsync(c => c.Id, c => new CallListPerson($"{c.FirstName} {c.LastName}".Trim(), c.Phone), ct);
        var inbound = await db.InboxMessages.AsNoTracking()
            .Where(m => m.Direction == MessageDirection.In && m.At >= weekAgo && ids.Contains(m.ContactId))
            .GroupBy(m => m.ContactId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return CallListRules.Build(signals, people, inbound, now, take);
    }

    /// Reply from a team member marks a texter lead HandedOver with this reason (Day 11): that person has been reached.
    private const string TexterHandedBack = "A team member replied.";

    /// The morning send: the full list by email to the workspace's alert recipients, the top five to the team's Telegram.
    public async Task<CallListSent> SendAsync(Workspace ws, CancellationToken ct)
    {
        var rows = await BuildAsync(ws, CallListRules.MaxRows, ct);
        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, ContactZones.FindOrUtc(ws.TimeZone)));
        var result = await alerts.SendAsync(CallListRules.TelegramText(ws.Name, rows, appBase),
            $"{ws.Name}: today's call list ({rows.Count})", CallListRules.EmailBody(ws.Name, rows, appBase), ct);
        var tracked = await db.Workspaces.SingleAsync(w => w.Id == ws.Id, ct);
        tracked.CallListSentOn = day;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Call list for {Workspace}: {Rows} people; {Result}", ws.Slug, rows.Count, result.Summary);
        return new CallListSent(rows.Count, result.Telegram, result.Email, day);
    }
}

/// Sends each workspace's call list once a day, at or after its CallListHour (workspace time). The free Render service
/// sleeps, so "8am" means the first check after 8am; CallListSentOn stops a second send that day.
/// CallList:PollSeconds sets how often it checks (default 300; 0 switches it off, as in the tests).
public sealed class CallListWorker(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock, ILogger<CallListWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("CallList:PollSeconds", 300);
        if (seconds <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        try
        {
            do
            {
                try { await RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Call list pass failed: {Reason}", ex.Message);
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        List<Workspace> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var all = await db.Workspaces.AsNoTracking().Where(w => w.CallListEnabled).ToListAsync(ct);
            var now = clock.GetUtcNow().UtcDateTime;
            due = all.Where(w => !w.IsPaused(PauseRules.CallList)).Where(w =>
            {
                var local = TimeZoneInfo.ConvertTimeFromUtc(now, ContactZones.FindOrUtc(w.TimeZone));
                return local.Hour >= w.CallListHour && w.CallListSentOn != DateOnly.FromDateTime(local);
            }).ToList();
        }
        foreach (var ws in due)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            await scope.ServiceProvider.GetRequiredService<CallListService>().SendAsync(ws, ct);
        }
    }
}
