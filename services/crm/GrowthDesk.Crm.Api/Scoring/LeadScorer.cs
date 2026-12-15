using System.Globalization;
using System.Text;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;

namespace GrowthDesk.Crm.Api.Scoring;

/// What scoring looks at for one lead: the lead's own fields plus its contact's tags, source and details.
public sealed record LeadFacts(string Source, string ContactSource, IReadOnlyList<string> Tags, string? Title, string? Notes,
    decimal? Value, bool HasEmail, bool HasPhone, DateTime CreatedAt);

public sealed record RuleHit(string Label, int Points);

public sealed record ScoreResult(int Score, Temperature Temperature, IReadOnlyList<RuleHit> Hits);

/// Rules-based lead scoring (Day 5). Every active rule that matches adds its points (negative points subtract);
/// the total is kept between 0 and 100 and falls in a band: Hot at HotAt or more, Warm at WarmAt or more, else Cool.
/// Pure and deterministic: the same lead and rules always give the same score, so tests and the lead page agree.
public static class LeadScorer
{
    public const int MaxPoints = 50;
    public const int MaxRules = 30;
    public const int MaxReason = 200;

    public static ScoreResult Score(IEnumerable<ScoringRule> rules, LeadFacts lead, int hotAt, int warmAt, DateTime now)
    {
        var hits = rules.Where(r => r.Active).OrderBy(r => r.Position)
            .Where(r => Matches(r, lead, now))
            .Select(r => new RuleHit(r.Label, Math.Clamp(r.Points, -MaxPoints, MaxPoints)))
            .ToList();
        var score = Math.Clamp(hits.Sum(h => h.Points), 0, 100);
        return new ScoreResult(score, Band(score, hotAt, warmAt), hits);
    }

    public static Temperature Band(int score, int hotAt, int warmAt) =>
        score >= hotAt ? Temperature.Hot : score >= warmAt ? Temperature.Warm : Temperature.Cool;

    public static bool Matches(ScoringRule rule, LeadFacts lead, DateTime now) => rule.Kind switch
    {
        ScoreRuleKind.SourceContains => Alternatives(rule.Value).Any(w => Has(lead.Source, w) || Has(lead.ContactSource, w)),
        ScoreRuleKind.HasTag => TagList.Clean(rule.Value) is { } tag && lead.Tags.Contains(tag),
        ScoreRuleKind.NotesContain => Alternatives(rule.Value).Any(w => Has(lead.Notes, w) || Has(lead.Title, w)),
        ScoreRuleKind.ValueAtLeast => ParseAmount(rule.Value) is { } min && lead.Value >= min,
        ScoreRuleKind.HasEmail => lead.HasEmail,
        ScoreRuleKind.HasPhone => lead.HasPhone,
        ScoreRuleKind.CreatedWithinDays => int.TryParse(rule.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            && days > 0 && lead.CreatedAt >= now.AddDays(-days),
        _ => false,
    };

    /// The one line shown on the lead when no AI writes it: "Hot (65): Wants to sell +20, Valuation quiz +20, …".
    /// Biggest effects first; cut to 200 characters on a whole item.
    public static string Reason(ScoreResult result)
    {
        var head = $"{result.Temperature} ({result.Score})";
        if (result.Hits.Count == 0) return $"{head}: no scoring rule matched.";
        var sb = new StringBuilder(head).Append(": ");
        var first = true;
        foreach (var h in result.Hits.OrderByDescending(h => Math.Abs(h.Points)))
        {
            var item = $"{h.Label} {(h.Points >= 0 ? "+" : "")}{h.Points}";
            if (sb.Length + 2 + item.Length + 3 > MaxReason) { sb.Append(", …"); break; }   // always room for ", …"
            if (!first) sb.Append(", ");
            sb.Append(item);
            first = false;
        }
        return sb.ToString();
    }

    /// Checks one rule as typed on the scoring page. Returns the problem, or null when it is fine.
    public static string? Validate(ScoreRuleKind kind, string? value, int points, string? label)
    {
        var v = value?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(label) || label.Trim().Length > 60) return "Give each rule a label of up to 60 characters.";
        if (points is 0 or < -MaxPoints or > MaxPoints) return $"Points must be between -{MaxPoints} and {MaxPoints}, and not 0.";
        return kind switch
        {
            ScoreRuleKind.SourceContains or ScoreRuleKind.NotesContain when v.Length is 0 or > 100
                => "Enter the words to look for (up to 100 characters; separate alternatives with |).",
            ScoreRuleKind.SourceContains or ScoreRuleKind.NotesContain when Alternatives(v).Any(w => w.Length < 2)
                => "Each alternative needs at least 2 characters.",
            ScoreRuleKind.HasTag when TagList.Clean(v) is null => "Enter the tag to look for.",
            ScoreRuleKind.ValueAtLeast when ParseAmount(v) is null => "Enter an amount of 0 or more.",
            ScoreRuleKind.CreatedWithinDays when !int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var d) || d is < 1 or > 365
                => "Enter a number of days from 1 to 365.",
            _ => null,
        };
    }

    /// The value as stored: tags cleaned, amounts and days as plain numbers, nothing for the yes/no rules.
    public static string Normalize(ScoreRuleKind kind, string? value) => kind switch
    {
        ScoreRuleKind.HasTag => TagList.Clean(value) ?? "",
        ScoreRuleKind.ValueAtLeast => ParseAmount(value)?.ToString(CultureInfo.InvariantCulture) ?? "",
        ScoreRuleKind.HasEmail or ScoreRuleKind.HasPhone => "",
        _ => string.Join("|", Alternatives(value ?? "")),
    };

    internal static IEnumerable<string> Alternatives(string value) =>
        value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Has(string? text, string word) =>
        text is not null && text.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static decimal? ParseAmount(string? value) =>
        decimal.TryParse(value?.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;
}
