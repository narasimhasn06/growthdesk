using System.Net.Mail;
using System.Text.RegularExpressions;
using System.Linq;

namespace GrowthDesk.Messaging.Api.Alerts;

public static class AlertRules
{
    // Ids and numbers change on every request; the rest of the sentence doesn't.
    private static readonly Regex Changing = new(
        @"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}|\d+", RegexOptions.Compiled);

    /// <summary>Same problem, same key: "crm: Lead 41 failed" and "crm: Lead 977 failed" group together.</summary>
    public static string ErrorKey(string service, string message)
    {
        var firstLine = message.Split('\n', 2)[0].Trim();
        var generic = Changing.Replace(firstLine, "#");
        return $"{service}:{(generic.Length > 120 ? generic[..120] : generic)}";
    }

    public static bool IsThrottled(DateTime? lastSentAt, DateTime now, int throttleMinutes) =>
        lastSentAt is { } last && now - last < TimeSpan.FromMinutes(throttleMinutes);

    public static bool QueueNeedsAlert(int waiting, int maxItems) => waiting > maxItems;

    /// Day 15: the approval-queue email repeats every QueueRemindHours while the queue stays backed up, not every hour,
    /// unless it has grown by at least maxItems more drafts since the last email (then it goes at once).
    public const int QueueRemindHours = 6;

    public static bool QueueReminderDue(DateTime? lastSentAt, int? lastWaiting, DateTime now, int waiting, int maxItems) =>
        lastSentAt is not { } last
        || now - last >= TimeSpan.FromHours(QueueRemindHours)
        || (lastWaiting is { } before && waiting - before >= Math.Max(1, maxItems));

    /// The count in an earlier approval-queue subject ("... backing up: 7 replies waiting"), or null.
    public static int? WaitingFromSubject(string subject)
    {
        var m = Regex.Match(subject, @"(\d+) repl(?:y|ies) waiting");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }

    /// Day 8: the oldest AI draft has waited at least maxHours.
    public static bool QueueTooOld(DateTime oldestUtc, DateTime nowUtc, int maxHours) => nowUtc - oldestUtc >= TimeSpan.FromHours(maxHours);

    /// <summary>A request log line (HTTP "GET" "/x" responded 500 in 1.7 ms) only repeats what the exception says.</summary>
    public static bool IsRequestSummary(string message) => message.StartsWith("HTTP ", StringComparison.Ordinal);

    public static string Hours(int n) => n == 1 ? "1 hour" : $"{n} hours";
    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254) return false;
        // No trimming here: the endpoint trims first, so text with spaces around it is a mistake to reject.
        return MailAddress.TryCreate(email, out var parsed) && parsed.Address == email;
    }    

        // Time of the last alert email that really went out. Failed sends and "No recipients" rows don't count.
    public static DateTime? LastSent(IEnumerable<(DateTime At, string Result)> rows) =>
        rows.Where(r => r.Result == "Sent").Select(r => (DateTime?)r.At).Max();
}