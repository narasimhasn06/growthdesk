using System.Text.RegularExpressions;

namespace GrowthDesk.Crm.Api.Calls;

public enum CallListKind { CallBack, MissedCall, HandedOver, HotLead, Qualified, WarmLead, BookingSoon }

/// One reason to call someone, before scoring: a call waiting for a call back, a missed call nobody returned, a lead the
/// AI texter handed over, a hot or warm lead, a qualified lead, or a valuation coming up. Bonus is extra points the
/// source gives (a keen caller).
public sealed record CallListSignal(Guid ContactId, CallListKind Kind, string Reason, DateTime At, string? Timeframe, string? Note,
    int Bonus = 0);

public sealed record CallListPerson(string Name, string? Phone);

/// A row of the call list: who, why, how soon they want to move, the latest note, and the score (0 to 100).
public sealed record CallListRow(Guid ContactId, string Name, string? Phone, int Score, IReadOnlyList<string> Reasons, string? Timeframe,
    string? Note, DateTime LastAt);

/// Day 14: the morning call list's order. Pure, so the tests can check it. A person's score adds up the points of each
/// kind of reason they have (once per kind), how soon they want to move, how much they've been in touch in the last
/// week, and a little for anything from the last day; it is capped at 100. Ties go to the most recent.
public static partial class CallListRules
{
    public const int MaxRows = 15;
    public const int TelegramRows = 5;

    public static int Points(CallListKind kind) => kind switch
    {
        CallListKind.CallBack => 40,
        CallListKind.MissedCall => 35,
        CallListKind.HandedOver => 35,
        CallListKind.HotLead => 30,
        CallListKind.Qualified => 20,
        CallListKind.BookingSoon => 20,
        CallListKind.WarmLead => 15,
        _ => 0,
    };

    /// "asap", "next week", "this month", "2 months" score 20; "3 months", "spring", "this year" 10; later or unsure 0.
    public static int TimeframeWeight(string? timeframe)
    {
        var t = timeframe?.Trim().ToLowerInvariant() ?? "";
        if (t.Length == 0) return 0;
        if (Soon().IsMatch(t)) return 20;
        if (Medium().IsMatch(t)) return 10;
        return 0;
    }

    public static List<CallListRow> Build(IEnumerable<CallListSignal> signals, IReadOnlyDictionary<Guid, CallListPerson> people,
        IReadOnlyDictionary<Guid, int> inboundLastWeek, DateTime nowUtc, int take = MaxRows)
    {
        var rows = new List<CallListRow>();
        foreach (var g in signals.Where(s => people.ContainsKey(s.ContactId)).GroupBy(s => s.ContactId))
        {
            var kinds = g.GroupBy(s => s.Kind).Select(k => k.OrderByDescending(s => s.Bonus).ThenByDescending(s => s.At).First())
                .OrderByDescending(s => Points(s.Kind)).ToList();
            var timeframe = g.Where(s => !string.IsNullOrWhiteSpace(s.Timeframe)).OrderByDescending(s => TimeframeWeight(s.Timeframe))
                .ThenByDescending(s => s.At).Select(s => s.Timeframe).FirstOrDefault();
            var last = g.Max(s => s.At);
            var score = kinds.Sum(s => Points(s.Kind) + s.Bonus)
                + TimeframeWeight(timeframe)
                + Math.Min(4, inboundLastWeek.GetValueOrDefault(g.Key)) * 5
                + (nowUtc - last <= TimeSpan.FromDays(1) ? 10 : 0);
            var note = g.Where(s => !string.IsNullOrWhiteSpace(s.Note)).OrderByDescending(s => s.At).Select(s => s.Note).FirstOrDefault();
            var p = people[g.Key];
            rows.Add(new CallListRow(g.Key, p.Name, p.Phone, Math.Min(100, score), kinds.Select(s => s.Reason).ToList(), timeframe,
                note is null ? null : CallAnalyzer.Cut(note, 160), last));
        }
        return rows.OrderByDescending(r => r.Score).ThenByDescending(r => r.LastAt).Take(take).ToList();
    }

    /// The email: one numbered line per person, with why and the latest note.
    public static string EmailBody(string business, IReadOnlyList<CallListRow> rows, string appBase)
    {
        if (rows.Count == 0) return $"Nobody is waiting for a call at {business} today. Nice work.\n\n{appBase}/calls";
        var lines = rows.Select((r, i) =>
            $"{i + 1}. {r.Name}{(r.Phone is null ? "" : $" ({r.Phone})")}: score {r.Score}\n" +
            $"   Why: {string.Join("; ", r.Reasons)}" +
            (r.Timeframe is null ? "" : $"\n   Timeframe: {r.Timeframe}") +
            (r.Note is null ? "" : $"\n   Note: {r.Note}") +
            $"\n   {appBase}/contacts/{r.ContactId}");
        return $"Good morning. Here is today's call list for {business}, most urgent first.\n\n{string.Join("\n\n", lines)}\n\n" +
               $"The full list, with call summaries: {appBase}/calls\n";
    }

    /// The Telegram summary: the top five, first names only.
    public static string TelegramText(string business, IReadOnlyList<CallListRow> rows, string appBase)
    {
        if (rows.Count == 0) return $"☀️ {business}: nobody waiting for a call today.";
        var top = rows.Take(TelegramRows).Select((r, i) => $"{i + 1}. {r.Name.Split(' ')[0]} ({r.Score}): {r.Reasons[0]}");
        return $"☀️ {business}: {rows.Count} to call today.\n{string.Join("\n", top)}\n{appBase}/calls";
    }

    [GeneratedRegex(@"\b(now|asap|a\.s\.a\.p|immediately|urgent(ly)?|today|tomorrow|this week|next week|\d+\s*days?|(a|one|1|two|2|couple of)\s*weeks?|\d+\s*weeks?|this month|next month|(a|one|1|two|2)\s*months?|within (a|the) month)\b")]
    private static partial Regex Soon();
    [GeneratedRegex(@"\b((3|three|4|four|few|couple of)\s*months?|spring|summer|autumn|fall|winter|this year|new year|quarter)\b")]
    private static partial Regex Medium();
}
