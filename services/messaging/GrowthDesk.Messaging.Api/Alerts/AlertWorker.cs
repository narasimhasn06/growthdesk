using System.Text;
using GrowthDesk.Messaging.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace GrowthDesk.Messaging.Api.Alerts;

public sealed class AlertWorker(IServiceScopeFactory scopes, IConfiguration config, IOptions<AlertOptions> options,
    TimeProvider clock, ILogger<AlertWorker> log) : BackgroundService
{
    // Schemas of the services whose error_log we read. Fixed names, never user input.
    // This service's own errors are left out on purpose: an error about sending email can't be emailed.
    private static readonly string[] Sources = ["identity", "crm"];

    private sealed record ErrorRow(long Id, DateTime At, string Service, string Message, string? CorrelationId);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.PollSeconds)));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await CheckOnceAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Alert check failed: {Reason}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task CheckOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MessagingDb>();
        var mail = scope.ServiceProvider.GetRequiredService<MailSender>();
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);   // read every time: changes apply without a restart
        var now = clock.GetUtcNow().UtcDateTime;

        await ScanErrorsAsync(db, mail, settings, now, ct);
        await ScanApprovalQueueAsync(db, mail, settings, now, ct);
    }

    /// Day 8: AI drafts waiting in the CRM's approval queue. One email when more than QueueMaxItems wait, or the oldest has
    /// waited QueueMaxHours, then (Day 15) a reminder every 6 hours while it stays that way, or at once if it grew by
    /// QueueMaxItems more since the last email.
    private async Task ScanApprovalQueueAsync(MessagingDb db, MailSender mail, AlertSettings s, DateTime now, CancellationToken ct)
    {
        if (!s.Enabled || !s.QueueAlerts) return;
        List<(string Workspace, int Waiting, DateTime Oldest)> rows;
        try { rows = await ReadApprovalQueueAsync(ct); }
        catch (NpgsqlException ex)            // the CRM hasn't created the table yet: try again next time
        {
            log.LogWarning("Could not read the AI approval queue: {Reason}", ex.Message);
            return;
        }
        var waiting = rows.Sum(r => r.Waiting);
        if (waiting == 0) return;
        var oldest = rows.Min(r => r.Oldest);
        if (!AlertRules.QueueNeedsAlert(waiting, s.QueueMaxItems) && !AlertRules.QueueTooOld(oldest, now, s.QueueMaxHours)) return;

        const string key = "approval-queue";
        var recent = await db.History.AsNoTracking()
            .Where(h => h.Kind == "ApprovalQueue" && h.Key == key)
            .OrderByDescending(h => h.At).Select(h => new { h.At, h.Result, h.Subject }).Take(20).ToListAsync(ct);
        var lastSent = recent.FirstOrDefault(h => h.Result == "Sent");
        if (!AlertRules.QueueReminderDue(lastSent?.At, lastSent is null ? null : AlertRules.WaitingFromSubject(lastSent.Subject), now,
                waiting, s.QueueMaxItems)) return;

        var hours = (int)Math.Floor((now - oldest).TotalHours);
        var subject = $"[GrowthDesk] AI approval queue backing up: {waiting} {(waiting == 1 ? "reply" : "replies")} waiting";
        var body = new StringBuilder(
            $"{waiting} AI-suggested {(waiting == 1 ? "reply is" : "replies are")} waiting for a person to approve or reject. " +
            $"The oldest has waited {(hours < 1 ? "under an hour" : AlertRules.Hours(hours))} " +
            $"(alert above {s.QueueMaxItems} waiting or after {AlertRules.Hours(s.QueueMaxHours)}).\n\n");
        foreach (var r in rows)
            body.AppendLine($"- {r.Workspace}: {r.Waiting} waiting, oldest since {r.Oldest:yyyy-MM-dd HH:mm} UTC");
        body.AppendLine($"\nOpen the approval queue: {options.Value.BaseUrl.TrimEnd('/')}/ai");
        await SendAndRecordAsync(db, mail, "ApprovalQueue", [(key, subject)], subject, body.ToString(), now, ct);
    }

    private async Task<List<(string Workspace, int Waiting, DateTime Oldest)>> ReadApprovalQueueAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """SELECT w."Slug", count(*)::int, min(d."CreatedAt") FROM crm.reply_drafts d JOIN crm.workspaces w ON w."Id" = d."WorkspaceId" WHERE d."Status" = 'Pending' GROUP BY w."Slug" ORDER BY 2 DESC""", conn);
        var rows = new List<(string, int, DateTime)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add((reader.GetString(0), reader.GetInt32(1), DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc)));
        return rows;
    }

    private async Task ScanErrorsAsync(MessagingDb db, MailSender mail, AlertSettings s, DateTime now, CancellationToken ct)
    {
        var fresh = new List<ErrorRow>();
        foreach (var source in Sources)
        {
            try
            {
                var state = await db.ScanStates.FirstOrDefaultAsync(x => x.Source == source, ct);
                if (state is null)            // first look at this table: start from now, so old errors don't flood the inbox
                {
                    db.ScanStates.Add(new ScanState { Source = source, LastId = await MaxIdAsync(source, ct) });
                    await db.SaveChangesAsync(ct);
                    continue;
                }
                var rows = await ReadErrorsAsync(source, state.LastId, ct);
                if (rows.Count == 0) continue;
                state.LastId = rows[^1].Id;
                await db.SaveChangesAsync(ct); // move on even when alerts are off, so switching them on doesn't replay the past
                fresh.AddRange(rows);
            }
            catch (NpgsqlException ex)         // the other service hasn't created its table yet: try again next time
            {
                log.LogWarning("Could not read {Source} errors: {Reason}", source, ex.Message);
            }
        }
        if (!s.Enabled || !s.ErrorAlerts || fresh.Count == 0) return;

        var toSend = new List<IGrouping<string, ErrorRow>>();
        var perRequest = fresh
            .GroupBy(r => r.CorrelationId ?? $"row:{r.Service}:{r.Id}")
            .Select(g => g.OrderBy(r => AlertRules.IsRequestSummary(r.Message))
                          .ThenBy(r => r.Service == "gateway")
                          .ThenBy(r => r.Id)
                          .First())
            .ToList();

        foreach (var group in perRequest.GroupBy(r => AlertRules.ErrorKey(r.Service, r.Message)))
        {
            var recent = await db.History.AsNoTracking()
                .Where(h => h.Kind == "Error" && h.Key == group.Key)
                .OrderByDescending(h => h.At)
                .Select(h => new { h.At, h.Result })
                .Take(20)
                .ToListAsync(ct);
            var last = AlertRules.LastSent(recent.Select(h => (h.At, h.Result)));

            if (!AlertRules.IsThrottled(last, now, s.ThrottleMinutes)) toSend.Add(group);
        }
        if (toSend.Count == 0) return;

        var subject = $"[GrowthDesk] {toSend.Count} new error type{(toSend.Count == 1 ? "" : "s")}";
        var body = new StringBuilder("GrowthDesk logged new errors. Stack traces are in each service's error_log table; search it by correlation id.\n\n");
        foreach (var group in toSend)
        {
            var first = group.First();
            body.AppendLine($"- {first.Service}: {group.Count()}x, first at {first.At:yyyy-MM-dd HH:mm:ss} UTC, correlation id {first.CorrelationId ?? "none"}");
            body.AppendLine($"  {Shorten(first.Message, 200)}");
        }
        var rowsToRecord = toSend.Select(g => (Key: g.Key, Subject: $"{g.First().Service}: {Shorten(g.First().Message, 150)}")).ToList();
        await SendAndRecordAsync(db, mail, "Error", rowsToRecord, subject, body.ToString(), now, ct);
    }

    private async Task SendAndRecordAsync(MessagingDb db, MailSender mail, string kind, List<(string Key, string Subject)> rows,
        string subject, string body, DateTime now, CancellationToken ct)
    {
        var to = await db.Recipients.AsNoTracking().Where(r => r.Enabled).Select(r => r.Email).ToListAsync(ct);
        string result;
        if (to.Count == 0) result = "No recipients";
        else
        {
            try { await mail.SendAsync(to, subject, body, ct); result = "Sent"; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Alert email not sent: {Reason}", ex.Message);
                result = "Failed";
            }
        }
        foreach (var (key, rowSubject) in rows)
            db.History.Add(new AlertHistory { At = now, Kind = kind, Key = key, Subject = Shorten(rowSubject, 200), Recipients = to.Count, Result = result });
        await db.SaveChangesAsync(ct);
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new NpgsqlConnection(config.GetConnectionString("Messaging"));
        await conn.OpenAsync(ct);
        return conn;
    }

    private async Task<long> MaxIdAsync(string source, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"""SELECT COALESCE(MAX("Id"), 0) FROM {source}.error_log""", conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    private async Task<List<ErrorRow>> ReadErrorsAsync(string source, long after, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            $"""SELECT "Id", "At", "Service", "Message", "CorrelationId" FROM {source}.error_log WHERE "Id" > @after ORDER BY "Id" LIMIT 200""", conn);
        cmd.Parameters.AddWithValue("after", after);
        var rows = new List<ErrorRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new ErrorRow(reader.GetInt64(0), reader.GetDateTime(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        return rows;
    }

    private static string Shorten(string text, int max)
    {
        var line = text.Split('\n')[0].Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }
}