using System.Globalization;
using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Bookings;

/// A free start time. Local is the workspace's wall-clock time; When is how the voice agent says it.
public sealed record Slot(DateTime StartUtc, DateTime Local, string When);

/// Day 13: the booking diary's rules. Pure, so the tests can check them without a database.
/// The diary has one calendar: a slot is free when no Booked row overlaps it. Times are offered on the workspace's
/// booking days, from BookingStartHour, one booking length apart, ending by BookingEndHour, in the workspace's time
/// zone (a clock change is handled by converting each wall-clock time on its own), at least BookingNoticeHours ahead
/// and no further than HorizonDays.
public static partial class BookingRules
{
    public const string VoiceBy = "Voice agent";
    public const string DefaultTitle = "Appointment";
    public const int HorizonDays = 21;
    public const int MaxNotes = 300;
    public const int MaxTitle = 60;
    public static readonly int[] MinuteChoices = [15, 20, 30, 45, 60, 90, 120];

    public static string Title(Workspace ws) => string.IsNullOrWhiteSpace(ws.BookingTitle) ? DefaultTitle : ws.BookingTitle.Trim();

    public static TimeZoneInfo Zone(Workspace ws) => ContactZones.FindOrUtc(ws.TimeZone);

    public static bool Opens(Workspace ws, DayOfWeek day) => (ws.BookingDays & (1 << (int)day)) != 0;

    public static int DaysMask(IEnumerable<int> days) => days.Where(d => d is >= 0 and <= 6).Distinct().Sum(d => 1 << d);

    public static int[] DaysList(int mask) => Enumerable.Range(0, 7).Where(d => (mask & (1 << d)) != 0).ToArray();

    /// Every start time the diary offers on a day (local wall-clock), before booked ones are taken out.
    public static IEnumerable<DateTime> Starts(Workspace ws, DateOnly day)
    {
        if (!Opens(ws, day.DayOfWeek) || ws.BookingEndHour <= ws.BookingStartHour) yield break;
        var minutes = Math.Max(15, ws.BookingMinutes);
        var end = day.ToDateTime(TimeOnly.MinValue).AddHours(ws.BookingEndHour);
        for (var t = day.ToDateTime(TimeOnly.MinValue).AddHours(ws.BookingStartHour); t.AddMinutes(minutes) <= end; t = t.AddMinutes(minutes))
            yield return t;
    }

    public static DateOnly Today(Workspace ws, DateTime nowUtc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Zone(ws)));

    /// Free slots in time order: on one day when Day is given, else from today onwards; take is the most to return.
    public static List<Slot> Free(Workspace ws, DateTime nowUtc, IReadOnlyCollection<(DateTime Start, int Minutes)> booked,
        DateOnly? day, string? part, int take)
    {
        var zone = Zone(ws);
        var earliest = nowUtc.AddHours(Math.Max(0, ws.BookingNoticeHours));
        var today = Today(ws, nowUtc);
        var horizon = today.AddDays(HorizonDays);
        var first = day is { } d0 && d0 > today ? d0 : today;
        var last = day ?? horizon;
        var result = new List<Slot>();
        for (var d = first; d <= last && d <= horizon && result.Count < take; d = d.AddDays(1))
            foreach (var local in Starts(ws, d))
            {
                if (!InPart(local, part) || !TryUtc(local, zone, out var utc) || utc < earliest) continue;
                if (Overlaps(booked, utc, ws.BookingMinutes)) continue;
                result.Add(new Slot(utc, local, Speak(local)));
                if (result.Count >= take) break;
            }
        return result;
    }

    public static bool Overlaps(IEnumerable<(DateTime Start, int Minutes)> booked, DateTime startUtc, int minutes)
    {
        var end = startUtc.AddMinutes(minutes);
        return booked.Any(b => b.Start < end && startUtc < b.Start.AddMinutes(b.Minutes));
    }

    /// Null when StartUtc is one of the diary's own start times, far enough ahead and inside the horizon; else why not.
    public static string? Problem(Workspace ws, DateTime startUtc, DateTime nowUtc)
    {
        var zone = Zone(ws);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), zone);
        var day = DateOnly.FromDateTime(local);
        if (startUtc < nowUtc.AddHours(Math.Max(0, ws.BookingNoticeHours)))
            return ws.BookingNoticeHours > 0 ? $"Bookings need at least {ws.BookingNoticeHours} hours' notice." : "That time has passed.";
        if (day > Today(ws, nowUtc).AddDays(HorizonDays)) return $"The diary is open {HorizonDays} days ahead.";
        if (!Opens(ws, day.DayOfWeek)) return $"There are no bookings on {local.ToString("dddd", CultureInfo.InvariantCulture)}s.";
        return Starts(ws, day).Contains(local) ? null : "That isn't one of the diary's start times.";
    }

    /// "morning" is before 12:00, "afternoon" 12:00 to 17:00, "evening" from 17:00; anything else means any time.
    public static bool InPart(DateTime local, string? part)
    {
        var p = part?.Trim().ToLowerInvariant() ?? "";
        if (p.Contains("morning")) return local.Hour < 12;
        if (p.Contains("afternoon")) return local.Hour is >= 12 and < 17;
        if (p.Contains("evening")) return local.Hour >= 17;
        return true;
    }

    private static bool TryUtc(DateTime local, TimeZoneInfo zone, out DateTime utc)
    {
        utc = default;
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified)) return false;   // the lost hour when the clocks go forward
        utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
        return true;
    }

    // ---- how times are said and read ----

    /// "Thursday 17 December at 10am", "… at 2:30pm": what the voice agent says and the confirmation text uses.
    public static string Speak(DateTime local) =>
        $"{local.ToString("dddd d MMMM", CultureInfo.InvariantCulture)} at {Clock(local)}";

    public static string Clock(DateTime local)
    {
        var h = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        var ampm = local.Hour < 12 ? "am" : "pm";
        return local.Minute == 0 ? $"{h}{ampm}" : $"{h}:{local.Minute:00}{ampm}";
    }

    public static string Speak(Workspace ws, DateTime startUtc) =>
        Speak(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), Zone(ws)));

    /// The slot id the agent passes back to book: the UTC start, e.g. "2026-12-17T10:00Z".
    public static string SlotId(DateTime startUtc) => startUtc.ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture);

    public static DateTime? ParseSlotId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return DateTime.TryParse(id.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var t) ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : null;
    }

    /// "Thursday 17 December: 9am, 10am and 11am. Friday 18 December: 2pm." Slots grouped by day, for speaking.
    public static string SpeakList(IReadOnlyList<Slot> slots)
    {
        var days = slots.GroupBy(s => DateOnly.FromDateTime(s.Local)).Select(g =>
        {
            var times = g.Select(s => Clock(s.Local)).ToList();
            var list = times.Count == 1 ? times[0] : $"{string.Join(", ", times.Take(times.Count - 1))} and {times[^1]}";
            return $"{g.First().Local.ToString("dddd d MMMM", CultureInfo.InvariantCulture)}: {list}.";
        });
        return string.Join(" ", days);
    }

    private static readonly string[] Weekdays = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// The day a caller asked for, in their words, as the agent passes it on: "tomorrow", "next Tuesday", "the 17th",
    /// "17 December", "2026-12-17". (null, true) means any day; (null, false) means it wasn't understood.
    public static (DateOnly? Day, bool Understood) ParseDay(string? text, DateOnly today)
    {
        var t = Spaces().Replace(NotWordy().Replace((text ?? "").ToLowerInvariant(), " "), " ").Trim();
        if (t.Length == 0 || AnyDay().IsMatch(t)) return (null, true);
        if (t.Contains("day after tomorrow")) return (today.AddDays(2), true);
        if (t.Contains("tomorrow")) return (today.AddDays(1), true);
        if (t.Contains("today")) return (today, true);
        if (t.Contains("next week"))
        {
            var toMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
            return (today.AddDays(toMonday == 0 ? 7 : toMonday), true);
        }

        if (Iso().Match(t) is { Success: true } iso && DateOnly.TryParseExact(iso.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var exact))
            return (exact, true);

        if (DayMonth().Match(t) is { Success: true } dm && Month(dm.Groups["m"].Value) is { } m1)
            return OnOrAfter(int.Parse(dm.Groups["d"].Value), m1, today) is { } a ? (a, true) : (null, false);
        if (MonthDay().Match(t) is { Success: true } md && Month(md.Groups["m"].Value) is { } m2)
            return OnOrAfter(int.Parse(md.Groups["d"].Value), m2, today) is { } b ? (b, true) : (null, false);
        if (Slash().Match(t) is { Success: true } sl)
            return OnOrAfter(int.Parse(sl.Groups["d"].Value), int.Parse(sl.Groups["m"].Value), today) is { } sd ? (sd, true) : (null, false);

        for (var i = 0; i < 7; i++)
            if (Regex.IsMatch(t, $@"\b{Weekdays[i]}\b|\b{Weekdays[i][..3]}\b"))
            {
                var diff = (i - (int)today.DayOfWeek + 7) % 7;
                if (diff == 0 && t.Contains("next")) diff = 7;
                return (today.AddDays(diff), true);
            }

        if (Ordinal().Match(t) is { Success: true } o)
        {
            var d = int.Parse(o.Groups["d"].Value);
            var guess = ThisOrNextMonth(d, today);
            return (guess, guess is not null);
        }
        return (null, false);
    }

    private static int? Month(string word)
    {
        var i = Array.IndexOf(Months, word.Length >= 3 ? word[..3] : word);
        return i < 0 ? null : i + 1;
    }

    /// The next date on or after today with that day and month: this year, else next year. Null when there is none (31 February).
    private static DateOnly? OnOrAfter(int day, int month, DateOnly today)
    {
        if (month is < 1 or > 12) return null;
        foreach (var y in new[] { today.Year, today.Year + 1 })
            if (day >= 1 && day <= DateTime.DaysInMonth(y, month) && new DateOnly(y, month, day) is var d && d >= today) return d;
        return null;
    }

    /// A bare "the 17th": this month, else next month.
    private static DateOnly? ThisOrNextMonth(int day, DateOnly today)
    {
        var next = today.AddMonths(1);
        foreach (var (y, m) in new[] { (today.Year, today.Month), (next.Year, next.Month) })
            if (day >= 1 && day <= DateTime.DaysInMonth(y, m) && new DateOnly(y, m, day) is var d && d >= today) return d;
        return null;
    }

    // ---- the texts ----

    public static string ConfirmText(Workspace ws, string? firstName, string title, DateTime startUtc) =>
        $"Hi {Name(firstName)}, your {Lower(title)} with {ws.Name} is booked for {Speak(ws, startUtc)}. " +
        "Reply here if you need to change it.";

    public static string CancelText(Workspace ws, string? firstName, string title, DateTime startUtc) =>
        $"Hi {Name(firstName)}, your {Lower(title)} with {ws.Name} on {Speak(ws, startUtc)} is cancelled. " +
        "Reply here or call us to book a new time.";

    public static string Name(string? first) => string.IsNullOrWhiteSpace(first) || first is "Unknown" ? "there" : first.Trim();

    private static string Lower(string title) =>
        title.Length > 1 && char.IsUpper(title[0]) && !char.IsUpper(title[1]) ? char.ToLowerInvariant(title[0]) + title[1..] : title;

    /// Notes in the caller's words, one line, cut to MaxNotes.
    public static string? CleanNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        var line = Spaces().Replace(notes, " ").Trim();
        return line.Length <= MaxNotes ? line : line[..MaxNotes];
    }

    [GeneratedRegex(@"[^a-z0-9/\- ]")] private static partial Regex NotWordy();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^(any|anytime|any time|any day|whenever|soonest|as soon as possible|asap|first available|next available|earliest|this week)$")]
    private static partial Regex AnyDay();
    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")] private static partial Regex Iso();
    [GeneratedRegex(@"\b(?<d>\d{1,2})(st|nd|rd|th)?( of)? (?<m>jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\b")]
    private static partial Regex DayMonth();
    [GeneratedRegex(@"\b(?<m>jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]* (the )?(?<d>\d{1,2})(st|nd|rd|th)?\b")]
    private static partial Regex MonthDay();
    [GeneratedRegex(@"\b(?<d>\d{1,2})/(?<m>\d{1,2})\b")] private static partial Regex Slash();
    [GeneratedRegex(@"\b(?<d>\d{1,2})(st|nd|rd|th)\b")] private static partial Regex Ordinal();
}
