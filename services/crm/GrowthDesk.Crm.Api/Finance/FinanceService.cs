using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Finance;

/// Day 32: reads the books, counts the last whole week and sends the report to the places every team alert goes to. One row
/// per week is taken first, as for the briefing (ADR 0014). The caller sets the workspace.
public sealed class FinanceService(CrmDb db, IBooks books, ITeamAlerts alerts, TimeProvider clock, IConfiguration config, ILogger<FinanceService> log)
{
    /// The scheduled send. Null when this week's report is sent, being sent, or given up on.
    public async Task<FinanceReport?> SendDueAsync(Workspace ws, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BookingRules.Today(ws, now);
        var week = FinanceRules.LastWeek(today);
        var row = await db.FinanceReports.AsNoTracking().FirstOrDefaultAsync(r => r.WeekStart == week, ct);
        if (row is null)
        {
            row = New(week, now, BriefingService.Schedule);
            if (!await AddAsync(row, ct)) return null;   // another copy of the service was faster
        }
        else
        {
            var stale = now - FinanceRules.Lease;
            var claimed = await db.FinanceReports.Where(r => r.Id == row.Id && (r.Status == BriefingStatus.Failed || r.Status == BriefingStatus.Sending)
                    && r.Attempts < FinanceRules.MaxAttempts && r.ClaimedAt <= stale)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, BriefingStatus.Sending).SetProperty(r => r.Attempts, r => r.Attempts + 1)
                    .SetProperty(r => r.ClaimedAt, now), ct);
            if (claimed == 0) return null;
        }
        return await SendAsync(ws, row.Id, week, today, scheduled: true, ct);
    }

    /// "Send report now": sends again even if the week's went out, and counts as it. Null while another send is running.
    public async Task<FinanceReport?> SendNowAsync(Workspace ws, string by, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BookingRules.Today(ws, now);
        var week = FinanceRules.LastWeek(today);
        by = InboxText.Cut(by, 80);
        var row = await db.FinanceReports.AsNoTracking().FirstOrDefaultAsync(r => r.WeekStart == week, ct);
        if (row is null)
        {
            row = New(week, now, by);
            if (!await AddAsync(row, ct)) return null;
        }
        else
        {
            var stale = now - FinanceRules.Lease;
            var claimed = await db.FinanceReports.Where(r => r.Id == row.Id && (r.Status != BriefingStatus.Sending || r.ClaimedAt <= stale))
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, BriefingStatus.Sending).SetProperty(r => r.Attempts, 1)
                    .SetProperty(r => r.ClaimedAt, now).SetProperty(r => r.By, by), ct);
            if (claimed == 0) return null;
        }
        return await SendAsync(ws, row.Id, week, today, scheduled: false, ct);
    }

    private static FinanceReport New(DateOnly week, DateTime now, string by) =>
        new() { WeekStart = week, Status = BriefingStatus.Sending, Attempts = 1, ClaimedAt = now, By = by };

    private async Task<bool> AddAsync(FinanceReport row, CancellationToken ct)
    {
        db.FinanceReports.Add(row);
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

    private async Task<FinanceReport> SendAsync(Workspace ws, Guid id, DateOnly week, DateOnly today, bool scheduled, CancellationToken ct)
    {
        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        FinanceFacts facts;
        try { facts = FinanceRules.Count(ws.Name, await books.ReadAsync(week.AddDays(-7), week.AddDays(6), ct), week, today); }
        catch (BooksException ex)
        {
            // an earlier report of this week goes from the page: its figures under "Not sent" would mislead
            var failed = await FinishAsync(id, r => (r.Status, r.Result, r.SentAt, r.Opening, r.Body) =
                (BriefingStatus.Failed, InboxText.Cut(ex.Message, 400), null, "", ""));
            log.LogWarning("Finance report for {Workspace}, try {Try}: {Reason}", ws.Slug, failed.Attempts, ex.Message);
            // whoever pressed the button reads it on the screen; a report that never came has to say so itself
            if (scheduled && failed.Attempts >= FinanceRules.MaxAttempts)
                await alerts.SendAsync($"⚠️ {ws.Name}: no finance report this week. {ex.Message}\n{appBase}/assistant", ct);
            return failed;
        }

        var opening = FinanceRules.Opening(facts);
        var body = FinanceRules.EmailBody(facts, opening, appBase);
        var result = await alerts.SendAsync(FinanceRules.TelegramText(facts, opening, appBase),
            $"{ws.Name}: finance report for {FinanceRules.Range(week)}", body, ct);
        var row = await FinishAsync(id, r =>
        {
            r.Status = BriefingRules.Outcome(result);
            r.SentAt = r.Status == BriefingStatus.Sent ? clock.GetUtcNow().UtcDateTime : null;
            r.Opening = InboxText.Cut(opening, 500);
            r.Body = InboxText.Cut(body, 8000);
            r.Result = InboxText.Cut(result.Summary, 400);
        });
        log.LogInformation("Finance report for {Workspace}, try {Try}: {Result}", ws.Slug, row.Attempts, result.Summary);
        return row;
    }

    /// Not cancelled at shutdown: it has been sent, and a new start must not send it again.
    private async Task<FinanceReport> FinishAsync(Guid id, Action<FinanceReport> set)
    {
        db.ChangeTracker.Clear();   // the row was claimed with a direct update, so read it fresh
        var row = await db.FinanceReports.SingleAsync(r => r.Id == id, CancellationToken.None);
        set(row);
        await db.SaveChangesAsync(CancellationToken.None);
        return row;
    }
}
