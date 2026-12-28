using System.Globalization;
using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;

namespace GrowthDesk.Crm.Api.Assistant;

/// One thing in today's diary. Local is the workspace's wall-clock time.
public sealed record DiaryLine(DateTime Local, int Minutes, string Title, string? Who, string? Place);

/// What the shop did yesterday, for a workspace that has one. Takings are per currency, before refunds.
public sealed record ShopFacts(int Orders, IReadOnlyList<string> Takings, int LowStock);

/// Everything the briefing says, counted before a word is written. Yesterday is the workspace's own day.
public sealed record BriefingFacts(string Business, string Industry, DateOnly Day, IReadOnlyList<DiaryLine> Diary,
    int NeedPerson, int Unread, int Drafts, int NewLeadsUnanswered, IReadOnlyList<CallListRow> CallFirst, int ToCall,
    int LeadsYesterday, int HotYesterday, int MessagesYesterday, int MissedYesterday, int BookedYesterday, int WonYesterday, string? WonValue,
    ShopFacts? Shop)
{
    /// Nothing today, nobody waiting: no AI call is worth it.
    public bool Quiet => Diary.Count == 0 && NeedPerson + Unread + Drafts + NewLeadsUnanswered + ToCall == 0;
}

/// A part of the briefing. The email and the Assistant page are both made from these. Path is the screen it is about.
public sealed record BriefingSection(string Title, string Path, IReadOnlyList<string> Lines);

/// Day 31: the briefing's rules. Pure, so the tests can check them without a database.
public static partial class BriefingRules
{
    public const int MinHour = 5, MaxHour = 12;
    public const int LateHours = 4;          // the free host sleeps: later than this, the morning is over
    public const int MaxAttempts = 3;
    public const int MaxOpening = 450;
    public const int CallFirstRows = 3;
    public const int DiaryRows = 12;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);   // a failed or cut-off try is repeated after this

    /// From BriefingHour until LateHours later, in the workspace's own time.
    public static bool InWindow(DateTime local, int hour) => local.Hour >= hour && local.Hour < hour + LateHours;

    public static BriefingStatus Outcome(TeamAlertResult r) => r.AnySent ? BriefingStatus.Sent
        : new[] { r.Telegram, r.Slack, r.Email }.Any(x => x.StartsWith("Failed", StringComparison.Ordinal)) ? BriefingStatus.Failed
        : BriefingStatus.Nowhere;

    public static string DayName(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    public static List<BriefingSection> Sections(BriefingFacts f)
    {
        var diary = f.Diary.Take(DiaryRows).Select(d => $"{BookingRules.Clock(d.Local)}, {d.Minutes} min: {d.Title}" +
            (d.Who is null ? "" : $", {d.Who}") + (d.Place is null ? "" : $" ({d.Place})")).ToList();
        if (f.Diary.Count > DiaryRows) diary.Add($"and {f.Diary.Count - DiaryRows} more");
        if (diary.Count == 0) diary.Add("Nothing in the diary.");

        var waiting = new List<string>();
        if (f.NeedPerson > 0) waiting.Add($"{Count(f.NeedPerson, "conversation needs", "conversations need")} a person");
        if (f.Unread > 0) waiting.Add($"{Count(f.Unread, "conversation has", "conversations have")} unread messages");
        if (f.Drafts > 0) waiting.Add($"{Count(f.Drafts, "AI draft waits", "AI drafts wait")} for approval");
        if (f.NewLeadsUnanswered > 0) waiting.Add($"{Count(f.NewLeadsUnanswered, "new lead has", "new leads have")} had no message yet");
        if (waiting.Count == 0) waiting.Add("Nobody is waiting for an answer.");

        var sections = new List<BriefingSection> { new("Today", "/assistant", diary), new("Waiting for you", "/inbox", waiting) };
        if (f.ToCall > 0)
        {
            var calls = f.CallFirst.Select(r => $"{r.Name}{(r.Phone is null ? "" : $", {r.Phone}")}: {r.Reasons[0]}").ToList();
            if (f.ToCall > f.CallFirst.Count) calls.Add($"and {f.ToCall - f.CallFirst.Count} more on the call list");
            sections.Add(new("Call first", "/calls", calls));
        }

        var yesterday = new List<string>
        {
            f.LeadsYesterday == 0 ? "No new leads" : $"{Count(f.LeadsYesterday, "new lead", "new leads")}{(f.HotYesterday > 0 ? $", {f.HotYesterday} hot" : "")}",
            $"{Count(f.MessagesYesterday, "message", "messages")} from customers",
        };
        if (f.MissedYesterday > 0) yesterday.Add(Count(f.MissedYesterday, "missed call", "missed calls"));
        if (f.BookedYesterday > 0) yesterday.Add(Count(f.BookedYesterday, "booking made", "bookings made"));
        if (f.WonYesterday > 0) yesterday.Add($"{Count(f.WonYesterday, "lead won", "leads won")}{(f.WonValue is null ? "" : $", {f.WonValue}")}");
        sections.Add(new("Yesterday", "/", yesterday));

        if (f.Shop is { } s)
            sections.Add(new("Shop", "/commerce",
            [
                s.Orders == 0 ? "No orders yesterday" : $"{Count(s.Orders, "order", "orders")} yesterday, {string.Join(" and ", s.Takings)} before refunds",
                s.LowStock == 0 ? "Nothing is low on stock" : $"{Count(s.LowStock, "product variant is", "product variants are")} low on stock",
            ]));
        return sections;
    }

    /// The opening lines without AI: at most three sentences, the most urgent first.
    public static string Opening(BriefingFacts f)
    {
        if (f.Quiet) return "A quiet start: nothing is in the diary and nobody is waiting.";
        var s = new List<string>();
        if (f.NeedPerson > 0) s.Add($"Start with the {Count(f.NeedPerson, "conversation that needs", "conversations that need")} a person.");
        if (f.NewLeadsUnanswered > 0) s.Add($"{Count(f.NewLeadsUnanswered, "new lead has", "new leads have")} had no message yet.");
        if (f.ToCall > 0) s.Add($"{Count(f.ToCall, "person is", "people are")} on today's call list.");
        if (f.Drafts > 0) s.Add($"{Count(f.Drafts, "AI draft waits", "AI drafts wait")} for approval.");
        if (f.Unread > 0) s.Add($"{Count(f.Unread, "conversation has", "conversations have")} unread messages.");
        s = s.Take(f.Diary.Count > 0 ? 2 : 3).ToList();
        if (f.Diary.Count > 0) s.Add($"{Count(f.Diary.Count, "event is", "events are")} in the diary, the first at {BookingRules.Clock(f.Diary[0].Local)}.");
        return string.Join(" ", s);
    }

    /// What the AI sees: counts and one clock time. No names, no titles, no message text.
    public static string Numbers(BriefingFacts f) => string.Join("\n",
    [
        $"events today: {f.Diary.Count}" + (f.Diary.Count > 0 ? $", the first at {BookingRules.Clock(f.Diary[0].Local)}" : ""),
        $"conversations that need a person: {f.NeedPerson}",
        $"conversations with unread messages: {f.Unread}",
        $"new leads without a first message: {f.NewLeadsUnanswered}",
        $"people on today's call list: {f.ToCall}",
        $"AI drafts waiting for approval: {f.Drafts}",
        $"new leads yesterday: {f.LeadsYesterday}, hot: {f.HotYesterday}",
        $"missed calls yesterday: {f.MissedYesterday}",
        .. f.Shop is { } s ? new[] { $"orders yesterday: {s.Orders}", $"product variants low on stock: {s.LowStock}" } : [],
    ]);

    /// Null when the AI's lines may be used; else what is wrong with them. Every figure, in digits or as a word from two to
    /// twelve, must be one of the figures it was given. That catches an invented number, not a right number in the wrong place:
    /// the counted facts stand directly below it.
    public static string? Problem(string? opening, string numbers)
    {
        if (string.IsNullOrWhiteSpace(opening)) return "The AI wrote nothing usable.";
        if (opening.Length > MaxOpening) return "The AI wrote too much.";
        if (LinkOrAddress().IsMatch(opening)) return "The AI wrote a link or an address.";
        var known = Figures().Matches(numbers).Select(m => m.Value).ToHashSet();
        foreach (Match m in Figures().Matches(opening))
            if (!known.Contains(m.Value)) return $"The AI wrote a figure that isn't in the facts ({m.Value}).";
        foreach (Match m in Words().Matches(opening))
        {
            var n = (Array.IndexOf(NumberWords, m.Value.ToLowerInvariant()) + 2).ToString(CultureInfo.InvariantCulture);
            if (!known.Contains(n)) return $"The AI wrote a figure that isn't in the facts ({m.Value}).";
        }
        return null;
    }

    public static string EmailBody(BriefingFacts f, string opening, string appBase) =>
        $"Good morning. This is {DayName(f.Day)} at {f.Business}.\n\n{opening}\n\n" +
        string.Join("\n\n", Sections(f).Select(s => $"{s.Title.ToUpperInvariant()}\n{string.Join("\n", s.Lines.Select(l => $"- {l}"))}\n{appBase}{s.Path}")) +
        $"\n\nChange the hour or switch this off: {appBase}/assistant\n";

    /// Telegram and Slack: the opening lines and the diary, without customers' names.
    public static string TelegramText(BriefingFacts f, string opening, string appBase)
    {
        var diary = f.Diary.Take(3).Select(d => $"{BookingRules.Clock(d.Local)} {CallAnalyzer.Cut(d.Title, 60)}").ToList();
        if (f.Diary.Count > 3) diary.Add($"and {f.Diary.Count - 3} more");
        return $"📋 {f.Business}, {DayName(f.Day)}\n{opening}" + (diary.Count == 0 ? "" : $"\n{string.Join("\n", diary)}") + $"\n{appBase}/assistant";
    }

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    private static readonly string[] NumberWords = ["two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    [GeneratedRegex(@"\d+")] private static partial Regex Figures();
    [GeneratedRegex(@"\b(two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b", RegexOptions.IgnoreCase)] private static partial Regex Words();
    [GeneratedRegex(@"https?:|www\.|\S@\S", RegexOptions.IgnoreCase)] private static partial Regex LinkOrAddress();
}
