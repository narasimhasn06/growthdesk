using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.WarRoom;

public static class FailureKinds
{
    public const string Delivery = "delivery", Access = "access", Alert = "alert", Message = "message", Pause = "pause";
}

/// A failure the watcher found. Key says which incident it belongs to.
public sealed record Found(string Key, string Title, string Kind, string RefId, DateTime At, string What);

/// Day 36: what counts as an incident. Not a failure that is still being retried, and not one refused message: a wrong number is
/// ordinary. Free of the database.
public static class IncidentRules
{
    public const string Access = "access", Alerts = "alerts", Messages = "messages", PausePrefix = "pause:";
    public const string System = "GrowthDesk";
    public const int MaxText = 500, MaxTitle = 160;
    public const int MessagesInAnHour = 3;
    public const int MaxAlertTries = 3;
    public static readonly TimeSpan Lookback = TimeSpan.FromHours(24), LongPause = TimeSpan.FromHours(24), Lease = TimeSpan.FromMinutes(5);

    public static string TitleOf(string key) => key switch
    {
        PauseRules.Store => "Store webhooks failed for good",
        PauseRules.Payments => "Payment webhooks failed for good",
        Access => "Access changes didn't reach the course or community site",
        Alerts => "Journey alerts didn't reach the automation",
        Messages => "Messages are being refused",
        _ => "Something failed",
    };

    /// The failures that belong in an incident now. Refused messages count from the third within an hour on, or when an
    /// incident about them is open already.
    public static List<Found> Relevant(IReadOnlyList<Found> found, IReadOnlySet<string> openKeys, DateTime now)
    {
        var messages = found.Where(f => f.Kind == FailureKinds.Message).ToList();
        var enough = openKeys.Contains(Messages) || messages.Count(m => m.At > now.AddHours(-1)) >= MessagesInAnHour;
        return found.Where(f => f.Kind != FailureKinds.Message || enough).ToList();
    }

    /// The one message the team gets. No customer names and no payloads: it goes to chats and mailboxes.
    public static (string Text, string Subject, string Body) Alert(string workspace, Incident i, string appBase)
    {
        var count = i.Failures > 1 ? $" ({i.Failures} failures so far)" : "";
        var link = $"{appBase}/war-room?incident={i.Id}";
        return ($"🚨 {workspace}: {i.Title}{count}.\n{link}", $"{workspace}: {i.Title}",
            $"{i.Title}{count}.\n\nMore failures of the same kind are added to this incident without another message. " +
            $"Open the War room to see what failed, replay it, or pause the automation:\n{link}\n");
    }

    public static string? CheckText(string? text, string what) => text?.Trim() switch
    {
        null or { Length: < 3 } => $"Write {what} in a few words.",
        { Length: > MaxText } => $"Use up to {MaxText} characters.",
        _ => null,
    };
}
