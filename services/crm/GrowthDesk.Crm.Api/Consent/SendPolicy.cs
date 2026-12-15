using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Consent;

public enum SendVerdict { Allowed, Deferred, Blocked }

/// The answer to "may we send this on this channel now?". NotBeforeUtc is set when Deferred.
public sealed record SendDecision(SendVerdict Verdict, string Reason, DateTime? NotBeforeUtc);

/// The one place that decides whether a message may go out (Day 5). In order:
/// 1. the contact needs an address on that channel (email, phone);
/// 2. the latest consent on that channel must be Granted (no record, or Withdrawn, blocks it);
/// 3. texts, WhatsApp, Telegram and calls only go out between TextingStartHour and TextingEndHour in the
///    contact's own time zone; outside them the message is Deferred to the next start, never dropped.
/// Email has no quiet hours. Pure, so tests can pin the clock and the zone.
public static class SendPolicy
{
    public static bool HasQuietHours(ConsentChannel channel) => channel != ConsentChannel.Email;

    public static SendDecision Decide(ConsentChannel channel, ConsentStatus? consent, bool hasAddress, TimeZoneInfo zone,
        int startHour, int endHour, DateTime nowUtc)
    {
        if (!hasAddress) return new(SendVerdict.Blocked, NoAddress(channel), null);
        if (consent is null) return new(SendVerdict.Blocked, $"No {Name(channel)} consent on record.", null);
        if (consent == ConsentStatus.Withdrawn) return new(SendVerdict.Blocked, $"{Name(channel)} consent withdrawn (opted out).", null);
        if (!HasQuietHours(channel)) return new(SendVerdict.Allowed, "Consent on record; email has no quiet hours.", null);

        var local = TimeZoneInfo.ConvertTimeFromUtc(Utc(nowUtc), zone);
        if (InWindow(local, startHour, endHour))
            return new(SendVerdict.Allowed, $"Consent on record; {local:HH:mm} is inside texting hours.", null);

        var next = NextWindowStartUtc(nowUtc, zone, startHour, endHour);
        var nextLocal = TimeZoneInfo.ConvertTimeFromUtc(next, zone);
        return new(SendVerdict.Deferred,
            $"It is {local:HH:mm} for them ({zone.Id}); texting hours are {startHour:00}:00–{endHour:00}:00, so it waits until {nextLocal:ddd HH:mm}.",
            next);
    }

    public static bool InWindow(DateTime local, int startHour, int endHour) => local.Hour >= startHour && local.Hour < endHour;

    /// The next moment texting hours open, as UTC. Before the start: today's start; after the end: tomorrow's.
    /// A start hour that falls in a daylight-saving gap moves to the first valid half hour after it.
    public static DateTime NextWindowStartUtc(DateTime nowUtc, TimeZoneInfo zone, int startHour, int endHour)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(Utc(nowUtc), zone);
        var day = local.Hour >= endHour ? local.Date.AddDays(1) : local.Date;
        var start = DateTime.SpecifyKind(day.AddHours(startHour), DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(start)) start = start.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(start, zone);
    }

    public static string Name(ConsentChannel c) => c switch
    {
        ConsentChannel.Sms => "SMS",
        ConsentChannel.WhatsApp => "WhatsApp",
        ConsentChannel.Telegram => "Telegram",
        ConsentChannel.Call => "Call",
        _ => "Email",
    };

    private static string NoAddress(ConsentChannel c) => c switch
    {
        ConsentChannel.Email => "No email address for this contact.",
        ConsentChannel.Telegram => "No Telegram chat linked to this contact yet (linking comes with the inbox, Day 6).",
        _ => "No phone number for this contact.",
    };

    private static DateTime Utc(DateTime d) => d.Kind == DateTimeKind.Utc ? d : DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
