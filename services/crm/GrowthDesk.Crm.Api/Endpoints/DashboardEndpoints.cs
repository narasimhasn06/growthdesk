using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record CountRow(string Label, int Count);
public sealed record DayCount(DateOnly Date, int Count);
public sealed record StageBar(Guid StageId, string Stage, string Kind, int Count, decimal Value);
public sealed record PipelineBars(Guid PipelineId, string Pipeline, IReadOnlyList<StageBar> Stages);
public sealed record LeadNumbers(int New, IReadOnlyList<CountRow> BySource, IReadOnlyList<DayCount> ByDay, int Hot, int Warm, int Cool);
public sealed record OutcomeNumbers(int Won, decimal WonValue, int Lost, int? WinRate);
/// Speed to lead: for each new lead in the period, the time from the lead arriving to the first message sent to them.
/// Measured: leads that got one. Automatic: first touches made by a journey rather than a person.
public sealed record SpeedNumbers(int Leads, int Measured, double? MedianSeconds, int Within5Min, int Automatic);
/// Day 11: a new lead still waiting for its first message (the dashboard counts the time up live), and what the
/// AI texter is doing with the new leads.
public sealed record WaitingLead(Guid LeadId, string Title, string ContactName, string Source, DateTime CreatedAt);
public sealed record TexterNumbers(bool Enabled, int Asking, int Qualified, int HandedOver);
/// Day 12: calls to the workspace's number in the period.
public sealed record CallNumbers(int Missed, int TextedBack, int Answered);
/// Day 13: bookings. Upcoming is every Booked one still to come; the others are in the period.
public sealed record BookingNumbers(int Upcoming, int Made, int ByVoice, int Cancelled);
public sealed record InboxNumbers(int Open, int Unread, int NeedsHuman, int PendingDrafts, int Inbound, int Outbound);
public sealed record JourneyNumbers(int ActiveJourneys, int InProgress, int Queued, int Deferred, int Blocked, int Notified);
public sealed record Dashboard(int Days, DateTime From, string Currency, LeadNumbers Leads, OutcomeNumbers Outcomes,
    SpeedNumbers Speed, IReadOnlyList<PipelineBars> Pipelines, InboxNumbers Inbox, JourneyNumbers Journeys,
    IReadOnlyList<WaitingLead> Waiting, TexterNumbers Texter, CallNumbers Calls, BookingNumbers Bookings,
    IReadOnlyList<GrowthDesk.Crm.Api.Calls.CallListRow> CallList);

/// Day 9: dashboard v1 for one workspace over the last 7, 30 or 90 days. Built from the same queries as the screens,
/// so a seat's dashboard counts only its own leads and contacts (query filters).
public static class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this RouteGroupBuilder w) => w.MapGet("/dashboard", Get);

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, TimeProvider clock, GrowthDesk.Crm.Api.Calls.CallListService callList,
        int? days, CancellationToken ct)
    {
        var span = days is 7 or 90 ? days.Value : 30;
        var now = clock.GetUtcNow().UtcDateTime;
        var from = now.Date.AddDays(1 - span);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var zone = ContactZones.FindOrUtc(ws.TimeZone);

        // New leads
        var fresh = await db.Leads.AsNoTracking().Where(l => l.CreatedAt >= from).OrderByDescending(l => l.CreatedAt)
            .Select(l => new { l.Id, l.ContactId, l.Source, l.CreatedAt }).Take(5000).ToListAsync(ct);
        var bySource = fresh.GroupBy(l => l.Source).Select(g => new CountRow(g.Key, g.Count()))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Label).ToList();
        var firstDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone)).AddDays(1 - span);
        var byDay = Enumerable.Range(0, span)
            .Select(i => firstDay.AddDays(i))
            .Select(d => new DayCount(d, fresh.Count(l => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(l.CreatedAt, zone)) == d)))
            .ToList();
        var bands = await db.Leads.AsNoTracking().Where(l => l.Stage!.Kind == StageKind.Open)
            .GroupBy(l => l.Temperature).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Band(Temperature t) => bands.Where(b => b.Key == t).Sum(b => b.Count);

        // Won and lost in the period
        var closed = await db.Leads.AsNoTracking().Where(l => l.StageChangedAt >= from && l.Stage!.Kind != StageKind.Open)
            .Select(l => new { l.Stage!.Kind, l.Value }).ToListAsync(ct);
        var won = closed.Where(c => c.Kind == StageKind.Won).ToList();
        var lost = closed.Count(c => c.Kind == StageKind.Lost);
        int? winRate = won.Count + lost == 0 ? null : (int)Math.Round(100.0 * won.Count / (won.Count + lost));

        // Speed to lead: the first message out to each new lead's contact, at or after the lead arrived
        var contactIds = fresh.Select(l => l.ContactId).Distinct().ToList();
        var outs = await db.InboxMessages.AsNoTracking()
            .Where(m => contactIds.Contains(m.ContactId) && m.Direction == MessageDirection.Out && m.At >= from
                && m.Status != MessageStatus.Blocked && m.Status != MessageStatus.Failed)
            .Select(m => new { m.ContactId, m.At, m.By }).ToListAsync(ct);
        var firsts = fresh.Select(l => outs.Where(o => o.ContactId == l.ContactId && o.At >= l.CreatedAt).MinBy(o => o.At) is { } first
                ? new { Seconds = (first.At - l.CreatedAt).TotalSeconds, Auto = first.By.StartsWith("Journey:") || first.By is "AI texter" or "Bot" }
                : null)
            .Where(x => x is not null).Select(x => x!).ToList();
        var speed = new SpeedNumbers(fresh.Count, firsts.Count, Median(firsts.Select(f => f.Seconds).ToList()),
            firsts.Count(f => f.Seconds <= 300), firsts.Count(f => f.Auto));

        // Day 11: new leads of the last three days nobody has written to yet, oldest first (the dashboard ticks the wait)
        var touched = outs.Select(o => (o.ContactId, o.At)).ToList();
        var waitingFrom = now.AddDays(-3);
        var waitingIds = fresh.Where(l => l.CreatedAt >= waitingFrom && !touched.Any(o => o.ContactId == l.ContactId && o.At >= l.CreatedAt))
            .Select(l => l.Id).ToList();
        var waiting = await db.Leads.AsNoTracking().Where(l => waitingIds.Contains(l.Id) && l.Stage!.Kind == StageKind.Open)
            .OrderBy(l => l.CreatedAt).Take(10)
            .Select(l => new WaitingLead(l.Id, l.Title, (l.Contact!.FirstName + " " + l.Contact.LastName).Trim(), l.Source, l.CreatedAt))
            .ToListAsync(ct);
        var qualify = await db.Leads.AsNoTracking().Where(l => l.Qualify != null && (l.QualifyAt >= from || l.Qualify == QualifyStatus.Asking))
            .GroupBy(l => l.Qualify).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Qualify(QualifyStatus q) => qualify.Where(x => x.Key == q).Sum(x => x.Count);

        // Day 12: through the contacts query, so a seat counts the calls of its own contacts
        var calls = await db.Calls.AsNoTracking().Where(c => c.At >= from && db.Contacts.Any(x => x.Id == c.ContactId))
            .Select(c => new { c.Outcome, Texted = c.OutboundId != null }).ToListAsync(ct);

        // Day 13: bookings, through the contacts query like calls
        var bookingRows = await db.Bookings.AsNoTracking()
            .Where(b => (b.CreatedAt >= from || b.CancelledAt >= from || (b.Status == BookingStatus.Booked && b.StartsAt > now))
                        && db.Contacts.Any(x => x.Id == b.ContactId))
            .Select(b => new { b.Status, b.StartsAt, b.CreatedAt, b.CancelledAt, b.By }).ToListAsync(ct);
        var bookingNumbers = new BookingNumbers(bookingRows.Count(b => b.Status == BookingStatus.Booked && b.StartsAt > now),
            bookingRows.Count(b => b.CreatedAt >= from), bookingRows.Count(b => b.CreatedAt >= from && b.By == BookingRules.VoiceBy),
            bookingRows.Count(b => b.CancelledAt >= from));

        // Pipelines: open leads per stage, with the value they carry
        var pipelines = await db.Pipelines.AsNoTracking().Include(p => p.Stages).OrderBy(p => p.Position).ToListAsync(ct);
        var perStage = await db.Leads.AsNoTracking()
            .Where(l => l.Stage!.Kind == StageKind.Open || l.StageChangedAt >= from)
            .GroupBy(l => l.StageId).Select(g => new { StageId = g.Key, Count = g.Count(), Value = g.Sum(l => l.Value ?? 0) })
            .ToListAsync(ct);
        var bars = pipelines.Select(p => new PipelineBars(p.Id, p.Name, p.Stages.OrderBy(s => s.Position)
            .Select(s => perStage.FirstOrDefault(x => x.StageId == s.Id) is { } hit
                ? new StageBar(s.Id, s.Name, s.Kind.ToString(), hit.Count, hit.Value)
                : new StageBar(s.Id, s.Name, s.Kind.ToString(), 0, 0)).ToList())).ToList();

        // Inbox
        var open = await db.Conversations.AsNoTracking().Where(c => c.Status == ConversationStatus.Open)
            .Select(c => new { c.Unread, c.NeedsHuman }).ToListAsync(ct);
        var pending = await db.ReplyDrafts.AsNoTracking().CountAsync(d => d.Status == DraftStatus.Pending, ct);
        var traffic = await db.InboxMessages.AsNoTracking().Where(m => m.At >= from)
            .GroupBy(m => m.Direction).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        // Journeys
        var activeJourneys = await db.Journeys.AsNoTracking().CountAsync(j => j.Active, ct);
        var inProgress = await db.JourneyEnrollments.AsNoTracking().CountAsync(e => e.Status == EnrollmentStatus.Active, ct);
        var outcomes = await db.JourneyEvents.AsNoTracking().Where(e => e.At >= from)
            .GroupBy(e => e.Outcome).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Outcome(string o) => outcomes.Where(x => x.Key == o).Sum(x => x.Count);

        return Results.Ok(new Dashboard(span, from, ws.Currency,
            new LeadNumbers(fresh.Count, bySource, byDay, Band(Temperature.Hot), Band(Temperature.Warm), Band(Temperature.Cool)),
            new OutcomeNumbers(won.Count, won.Sum(w => w.Value ?? 0), lost, winRate),
            speed, bars,
            new InboxNumbers(open.Count, open.Count(c => c.Unread > 0), open.Count(c => c.NeedsHuman), pending,
                traffic.Where(t => t.Key == MessageDirection.In).Sum(t => t.Count), traffic.Where(t => t.Key == MessageDirection.Out).Sum(t => t.Count)),
            new JourneyNumbers(activeJourneys, inProgress, Outcome("Queued"), Outcome("Deferred"), Outcome("Blocked"), Outcome("Notified")),
            waiting, new TexterNumbers(ws.TexterEnabled, Qualify(QualifyStatus.Asking), Qualify(QualifyStatus.Qualified),
                Qualify(QualifyStatus.HandedOver)),
            new CallNumbers(calls.Count(c => c.Outcome == CallOutcome.Missed), calls.Count(c => c.Texted),
                calls.Count(c => c.Outcome == CallOutcome.Answered)), bookingNumbers,
            await callList.BuildAsync(ws, 5, ct)));   // Day 14: today's call list, top five
    }

    internal static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
