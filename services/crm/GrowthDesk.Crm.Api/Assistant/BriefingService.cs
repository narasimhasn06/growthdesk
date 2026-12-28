using System.Globalization;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Assistant;

/// Day 31: collects the facts with the same queries as the screens (a seat sees its own contacts only), writes the briefing
/// and sends it to the places every team alert goes to. The caller sets the workspace.
public sealed class BriefingService(CrmDb db, CallListService callList, BriefingWriter writer, ITeamAlerts alerts, TimeProvider clock,
    IConfiguration config, ILogger<BriefingService> log)
{
    public const string Schedule = "Schedule";

    public async Task<BriefingFacts> FactsAsync(Workspace ws, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var zone = BookingRules.Zone(ws);
        var today = BookingRules.Today(ws, now);
        var start = DayStart(today, zone);
        var end = DayStart(today.AddDays(1), zone);
        var before = DayStart(today.AddDays(-1), zone);
        DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, zone);

        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Booked && b.StartsAt >= start && b.StartsAt < end && db.Contacts.Any(c => c.Id == b.ContactId))
            .Select(b => new { b.StartsAt, b.Minutes, b.Title, b.Contact!.FirstName, b.Contact.LastName }).ToListAsync(ct);
        var events = await db.TeamEvents.AsNoTracking().Where(e => e.StartsAt >= start && e.StartsAt < end)
            .Select(e => new { e.StartsAt, e.Minutes, e.Title, e.Place }).ToListAsync(ct);
        var diary = bookings.Select(b => new DiaryLine(Local(b.StartsAt), b.Minutes, b.Title, $"{b.FirstName} {b.LastName}".Trim(), null))
            .Concat(events.Select(e => new DiaryLine(Local(e.StartsAt), e.Minutes, e.Title, null, e.Place)))
            .OrderBy(d => d.Local).ThenBy(d => d.Title, StringComparer.Ordinal).ToList();

        // waiting now
        var open = db.Conversations.AsNoTracking().Where(c => c.Status == ConversationStatus.Open);
        var needPerson = await open.CountAsync(c => c.NeedsHuman, ct);
        var unread = await open.CountAsync(c => c.Unread > 0 && !c.NeedsHuman, ct);   // each conversation is counted once
        var drafts = await db.ReplyDrafts.AsNoTracking().CountAsync(d => d.Status == DraftStatus.Pending, ct);
        var threeDays = now.AddDays(-3);   // as "New leads waiting for a first message" on the dashboard
        var unanswered = await db.Leads.AsNoTracking().CountAsync(l => l.CreatedAt >= threeDays && l.Stage!.Kind == StageKind.Open
            && !db.InboxMessages.Any(m => m.ContactId == l.ContactId && m.Direction == MessageDirection.Out && m.At >= l.CreatedAt
                && m.Status != MessageStatus.Blocked && m.Status != MessageStatus.Failed), ct);
        var calls = await callList.BuildAsync(ws, int.MaxValue, ct);

        // yesterday
        var leads = await db.Leads.AsNoTracking().Where(l => l.CreatedAt >= before && l.CreatedAt < start)
            .GroupBy(l => l.Temperature).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var messages = await db.InboxMessages.AsNoTracking()
            .CountAsync(m => m.Direction == MessageDirection.In && m.At >= before && m.At < start, ct);
        var missed = await db.Calls.AsNoTracking().CountAsync(c => c.Outcome == CallOutcome.Missed && c.At >= before && c.At < start
            && db.Contacts.Any(x => x.Id == c.ContactId), ct);
        var booked = await db.Bookings.AsNoTracking()
            .CountAsync(b => b.CreatedAt >= before && b.CreatedAt < start && db.Contacts.Any(c => c.Id == b.ContactId), ct);
        var won = await db.Leads.AsNoTracking()
            .Where(l => l.Stage!.Kind == StageKind.Won && l.StageChangedAt >= before && l.StageChangedAt < start)
            .Select(l => l.Value ?? 0).ToListAsync(ct);

        ShopFacts? shop = null;
        if (ws.ShopDomain.Length > 0)
        {
            var orders = await db.Orders.AsNoTracking().Where(o => o.PlacedAt >= before && o.PlacedAt < start && o.CancelledAt == null)
                .GroupBy(o => o.Currency).Select(g => new { Currency = g.Key, Count = g.Count(), Total = g.Sum(o => o.Total) }).ToListAsync(ct);
            var low = await db.ProductVariants.AsNoTracking().CountAsync(v => v.InventoryQuantity != null && v.InventoryQuantity <= ws.LowStockAt
                && db.Products.Any(p => p.Id == v.ProductId && p.DeletedAt == null), ct);
            shop = new(orders.Sum(o => o.Count), orders.OrderBy(o => o.Currency).Select(o => Money(o.Total, o.Currency)).ToList(), low);
        }

        return new BriefingFacts(ws.Name, ws.Industry, today, diary, needPerson, unread, drafts, unanswered,
            calls.Take(BriefingRules.CallFirstRows).ToList(), calls.Count,
            leads.Sum(l => l.Count), leads.Where(l => l.Key == Temperature.Hot).Sum(l => l.Count), messages, missed, booked,
            won.Count, won.Sum() > 0 ? Money(won.Sum(), ws.Currency) : null, shop);
    }

    /// The scheduled send. Takes today's row first; null when today's briefing is sent, being sent, or given up on.
    public async Task<Briefing?> SendDueAsync(Workspace ws, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var day = BookingRules.Today(ws, now);
        var row = await db.Briefings.AsNoTracking().FirstOrDefaultAsync(b => b.Day == day, ct);
        if (row is null)
        {
            row = new Briefing { Day = day, Status = BriefingStatus.Sending, Attempts = 1, ClaimedAt = now, By = Schedule };
            if (!await AddAsync(row, ct)) return null;   // another copy of the service was faster
        }
        else
        {
            var stale = now - BriefingRules.Lease;
            var claimed = await db.Briefings.Where(b => b.Id == row.Id && (b.Status == BriefingStatus.Failed || b.Status == BriefingStatus.Sending)
                    && b.Attempts < BriefingRules.MaxAttempts && b.ClaimedAt <= stale)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, BriefingStatus.Sending).SetProperty(b => b.Attempts, b => b.Attempts + 1)
                    .SetProperty(b => b.ClaimedAt, now), ct);
            if (claimed == 0) return null;
        }
        return await SendAsync(ws, row.Id, ct);
    }

    /// "Send now": sends again even if today's went out, and counts as today's. Null while another send of today is running.
    public async Task<Briefing?> SendNowAsync(Workspace ws, string by, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var day = BookingRules.Today(ws, now);
        by = InboxText.Cut(by, 80);
        var row = await db.Briefings.AsNoTracking().FirstOrDefaultAsync(b => b.Day == day, ct);
        if (row is null)
        {
            row = new Briefing { Day = day, Status = BriefingStatus.Sending, Attempts = 1, ClaimedAt = now, By = by };
            if (!await AddAsync(row, ct)) return null;
        }
        else
        {
            var stale = now - BriefingRules.Lease;
            var claimed = await db.Briefings.Where(b => b.Id == row.Id && (b.Status != BriefingStatus.Sending || b.ClaimedAt <= stale))
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, BriefingStatus.Sending).SetProperty(b => b.Attempts, 1)
                    .SetProperty(b => b.ClaimedAt, now).SetProperty(b => b.By, by), ct);
            if (claimed == 0) return null;
        }
        return await SendAsync(ws, row.Id, ct);
    }

    private async Task<bool> AddAsync(Briefing row, CancellationToken ct)
    {
        db.Briefings.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(row).State = EntityState.Detached;
            return false;
        }
    }

    private async Task<Briefing> SendAsync(Workspace ws, Guid id, CancellationToken ct)
    {
        var facts = await FactsAsync(ws, ct);
        var opening = await writer.WriteAsync(facts, ct);
        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        var body = BriefingRules.EmailBody(facts, opening.Text, appBase);
        var result = await alerts.SendAsync(BriefingRules.TelegramText(facts, opening.Text, appBase),
            $"{ws.Name}: your briefing for {BriefingRules.DayName(facts.Day)}", body, ct);

        db.ChangeTracker.Clear();   // the row was claimed with a direct update, so read it fresh
        var row = await db.Briefings.SingleAsync(b => b.Id == id, ct);
        row.Status = BriefingRules.Outcome(result);
        row.SentAt = row.Status == BriefingStatus.Sent ? clock.GetUtcNow().UtcDateTime : null;
        row.Opening = InboxText.Cut(opening.Text, 500);
        row.Body = InboxText.Cut(body, 8000);
        row.WrittenBy = opening.By;
        row.Note = opening.Note;
        row.Result = InboxText.Cut(result.Summary, 400);
        await db.SaveChangesAsync(CancellationToken.None);   // it has been sent: a shutdown now must not send it again
        log.LogInformation("Briefing for {Workspace}, try {Try}, opening by {By}: {Result}", ws.Slug, row.Attempts, opening.By, result.Summary);
        return row;
    }

    /// Midnight in the workspace's zone, as UTC. Where the clocks change at midnight, the day starts an hour later.
    internal static DateTime DayStart(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    private static string Money(decimal value, string currency) => $"{currency} {value.ToString("#,##0.##", CultureInfo.InvariantCulture)}";
}
