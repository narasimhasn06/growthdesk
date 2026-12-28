using System.Globalization;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Assistant;

/// An event a reminder is due for: a customer booking (with the contact) or one of the team's own.
public sealed record DueEvent(bool Booking, Guid Id, string Title, DateTime StartsAt, int Minutes, string? Who, string? Phone, Guid? ContactId,
    string? Place, string? Notes);

/// Day 31: what the reminder says and when a typed date and time is good. Pure.
public static class ReminderRules
{
    public const int MaxTries = 3;
    public const int MaxDaysAhead = 366;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);   // a failed or cut-off try is repeated after this
    public static readonly int[] MinuteChoices = [15, 30, 60, 120];

    /// "1 hour", "2 hours", "45 minutes". The worker looks once a minute, so a minute or two off the hour still counts as it.
    public static string InTime(TimeSpan left)
    {
        var m = (int)Math.Ceiling(left.TotalMinutes);
        if (m is >= 58 and <= 61) return "1 hour";
        if (m is >= 118 and <= 121) return "2 hours";
        return m <= 1 ? "1 minute" : $"{m} minutes";
    }

    /// Telegram and Slack: what, who, when.
    public static string Text(Workspace ws, DueEvent e, DateTime nowUtc, string appBase) =>
        $"⏰ {ws.Name}: {Headline(ws, e, nowUtc)}\n{Link(e, appBase)}";

    public static string Subject(Workspace ws, DueEvent e, DateTime nowUtc) =>
        $"{ws.Name}: {e.Title} in {InTime(e.StartsAt - nowUtc)}";

    /// The email also has the phone number, the place and the notes.
    public static string EmailBody(Workspace ws, DueEvent e, DateTime nowUtc, string appBase)
    {
        var lines = new List<string> { Headline(ws, e, nowUtc), "", $"When: {BookingRules.Speak(ws, e.StartsAt)}, {e.Minutes} minutes" };
        if (e.Phone is not null) lines.Add($"Phone: {e.Phone}");
        if (e.Place is not null) lines.Add($"Where: {e.Place}");
        if (e.Notes is not null) lines.Add($"Notes: {e.Notes}");
        lines.Add("");
        lines.Add(Link(e, appBase));
        return string.Join("\n", lines);
    }

    private static string Headline(Workspace ws, DueEvent e, DateTime nowUtc) =>
        $"{e.Title}{(e.Who is null ? "" : $" with {e.Who}")} in {InTime(e.StartsAt - nowUtc)}, at " +
        $"{BookingRules.Clock(TimeZoneInfo.ConvertTimeFromUtc(e.StartsAt, BookingRules.Zone(ws)))}.";

    private static string Link(DueEvent e, string appBase) => e.ContactId is { } id ? $"{appBase}/contacts/{id}" : $"{appBase}/assistant";

    /// "2026-12-28" and "14:30" in the workspace's zone, as UTC; or what is wrong with them.
    public static (DateTime Utc, string? Problem) Start(Workspace ws, string? date, string? time, DateTime nowUtc)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            || !TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return (default, "Give a date and a time.");
        var local = d.ToDateTime(t);
        var zone = BookingRules.Zone(ws);
        if (zone.IsInvalidTime(local)) return (default, "The clocks go forward then, so that time doesn't exist. Choose another one.");
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        if (utc <= nowUtc) return (default, $"That time has passed in {ws.TimeZone}.");
        return utc > nowUtc.AddDays(MaxDaysAhead) ? (default, "Choose a day within a year.") : (utc, null);
    }
}
