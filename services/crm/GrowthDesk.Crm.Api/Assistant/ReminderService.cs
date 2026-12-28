using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Assistant;

/// Day 31: one reminder to the team before every booking and team event. Each try first takes the row in the database, for
/// that start time and only while it is still booked, so two copies of the service don't both send, and an event that is
/// cancelled or moved meanwhile isn't announced at its old time. The caller sets the workspace.
public sealed class ReminderService(CrmDb db, ITeamAlerts alerts, TimeProvider clock, IConfiguration config, ILogger<ReminderService> log)
{
    public async Task<int> SendDueAsync(Workspace ws, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var until = now.AddMinutes(ws.ReminderMinutes);
        var stale = now - ReminderRules.Lease;
        var due = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Booked && b.StartsAt > now && b.StartsAt <= until && b.RemindedAt == null
                && b.ReminderTries < ReminderRules.MaxTries && (b.ReminderClaimedAt == null || b.ReminderClaimedAt <= stale))
            .Select(b => new DueEvent(true, b.Id, b.Title, b.StartsAt, b.Minutes, (b.Contact!.FirstName + " " + b.Contact.LastName).Trim(),
                b.Contact.Phone, b.ContactId, null, b.Notes)).ToListAsync(ct);
        due.AddRange(await db.TeamEvents.AsNoTracking()
            .Where(e => e.StartsAt > now && e.StartsAt <= until && e.RemindedAt == null
                && e.ReminderTries < ReminderRules.MaxTries && (e.ReminderClaimedAt == null || e.ReminderClaimedAt <= stale))
            .Select(e => new DueEvent(false, e.Id, e.Title, e.StartsAt, e.Minutes, null, null, null, e.Place, e.Notes)).ToListAsync(ct));

        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        var sent = 0;
        foreach (var e in due.OrderBy(e => e.StartsAt))
        {
            if (!await ClaimAsync(e, now, stale, ct)) continue;
            var at = clock.GetUtcNow().UtcDateTime;
            var result = await alerts.SendAsync(ReminderRules.Text(ws, e, at, appBase), ReminderRules.Subject(ws, e, at),
                ReminderRules.EmailBody(ws, e, at, appBase), ct);
            var outcome = BriefingRules.Outcome(result);
            await FinishAsync(e, outcome == BriefingStatus.Failed ? null : at, InboxText.Cut(result.Summary, 200));
            if (outcome == BriefingStatus.Sent) sent++;
            log.LogInformation("Reminder for {Kind} {Id} in {Workspace}: {Result}", e.Booking ? "booking" : "event", e.Id, ws.Slug, result.Summary);
        }
        return sent;
    }

    private async Task<bool> ClaimAsync(DueEvent e, DateTime now, DateTime stale, CancellationToken ct) => 1 == (e.Booking
        ? await db.Bookings.Where(b => b.Id == e.Id && b.StartsAt == e.StartsAt && b.Status == BookingStatus.Booked && b.RemindedAt == null
                && (b.ReminderClaimedAt == null || b.ReminderClaimedAt <= stale))
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.ReminderClaimedAt, now).SetProperty(b => b.ReminderTries, b => b.ReminderTries + 1), ct)
        : await db.TeamEvents.Where(x => x.Id == e.Id && x.StartsAt == e.StartsAt && x.RemindedAt == null
                && (x.ReminderClaimedAt == null || x.ReminderClaimedAt <= stale))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.ReminderClaimedAt, now).SetProperty(x => x.ReminderTries, x => x.ReminderTries + 1), ct));

    /// Not cancelled at shutdown: the message is out. For the same start time only: an event moved meanwhile gets its own reminder.
    private async Task FinishAsync(DueEvent e, DateTime? remindedAt, string note)
    {
        if (e.Booking)
            await db.Bookings.Where(b => b.Id == e.Id && b.StartsAt == e.StartsAt)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.RemindedAt, remindedAt).SetProperty(b => b.ReminderNote, note));
        else
            await db.TeamEvents.Where(x => x.Id == e.Id && x.StartsAt == e.StartsAt)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.RemindedAt, remindedAt).SetProperty(x => x.ReminderNote, note));
    }
}
