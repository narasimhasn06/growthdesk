using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Texter;

// Day 11: the AI texter. A new lead from a form or an ad gets three questions (when, how much, where) by SMS, WhatsApp
// or Telegram. The model only READS the replies (TexterReader): every text the lead gets is one of the fixed sentences
// below, with the workspace's own questions, so it can go out without anyone approving it, never invents a price or a
// promise, and nothing in a reply can make it say something else. Some replies always go to a person (Next).

public enum TexterField { Timeframe, Budget, Area }

/// What one reply says. Answers are the lead's own short words (null: not in this reply); the flags are the reasons
/// a person should take over. By is "ai" or "rules".
public sealed record TexterReading(string? Timeframe, string? Budget, string? Area, MessageMood Mood, bool WantsPerson,
    bool PriceQuestion, bool LegalOrSafety, string By)
{
    public static readonly TexterReading Nothing = new(null, null, null, MessageMood.Neutral, false, false, false, "rules");
}

/// Where the texter is with one lead.
public sealed record TexterState(QualifyStatus? Status, TexterField? Asking, string? Timeframe, string? Budget, string? Area,
    int Misses);

/// What to do with one reply: the text to send back, and the lead's new state. Handoff: a person takes over (Reason
/// says why). Done: all three answers are in.
public sealed record TexterTurn(string Reply, QualifyStatus Status, TexterField? Asking, string? Timeframe, string? Budget,
    string? Area, int Misses, bool Handoff, bool Done, string? Reason);

public static class TexterRules
{
    public const string By = "AI texter";
    public const int MaxMisses = 2;
    public const int MaxAnswer = 80;
    public const int MaxQuestion = 160;
    /// Only leads that arrived in the last 30 days are qualified.
    public static readonly TimeSpan LeadWindow = TimeSpan.FromDays(30);

    public const string DefaultTimeframe = "When are you hoping to move?";
    public const string DefaultBudget = "Roughly what budget or price range do you have in mind?";
    public const string DefaultArea = "Which area or postcode are you looking in?";

    public static readonly TexterField[] Order = [TexterField.Timeframe, TexterField.Budget, TexterField.Area];

    public static bool Runs(Workspace ws, MessageChannel channel) =>
        ws.TexterEnabled && channel is MessageChannel.Sms or MessageChannel.WhatsApp or MessageChannel.Telegram;

    public static string Question(Workspace ws, TexterField f)
    {
        var own = f switch
        {
            TexterField.Timeframe => ws.TexterTimeframeQuestion,
            TexterField.Budget => ws.TexterBudgetQuestion,
            _ => ws.TexterAreaQuestion,
        };
        return string.IsNullOrWhiteSpace(own) ? Default(f) : own.Trim();
    }

    public static string Default(TexterField f) => f switch
    {
        TexterField.Timeframe => DefaultTimeframe,
        TexterField.Budget => DefaultBudget,
        _ => DefaultArea,
    };

    public static string Key(TexterField f) => f.ToString().ToLowerInvariant();

    public static TexterField? Parse(string? key) =>
        Enum.TryParse<TexterField>(key, true, out var f) && Enum.IsDefined(f) ? f : null;

    /// The reasons a person takes over, most serious first. Null when the texter may carry on.
    public static string? HandoffReason(TexterReading r) =>
        r.LegalOrSafety ? "Mentions a legal or safety matter."
        : r.Mood is MessageMood.Angry or MessageMood.Negative ? "Sounds upset."
        : r.WantsPerson ? "Asked to talk to a person."
        : r.PriceQuestion ? "Asked about prices or fees."
        : null;

    public static TexterTurn Next(Workspace ws, TexterState s, TexterReading r, string? firstName)
    {
        var name = string.IsNullOrWhiteSpace(firstName) ? "" : " " + firstName.Trim();
        // Answers given before are kept; a new answer to the same question does not overwrite them.
        var timeframe = s.Timeframe ?? Clean(r.Timeframe);
        var budget = s.Budget ?? Clean(r.Budget);
        var area = s.Area ?? Clean(r.Area);
        var learned = (s.Timeframe is null && timeframe is not null) || (s.Budget is null && budget is not null)
            || (s.Area is null && area is not null);

        if (HandoffReason(r) is { } reason)
            return Handoff(name, timeframe, budget, area, s.Misses, reason);

        // A reply counts as a miss only once the texter has asked something and the reply answered nothing.
        var misses = s.Asking is null || learned ? 0 : s.Misses + 1;
        if (misses >= MaxMisses)
            return Handoff(name, timeframe, budget, area, misses, "Two replies in a row didn't answer the question.");

        TexterField? next = timeframe is null ? TexterField.Timeframe : budget is null ? TexterField.Budget
            : area is null ? TexterField.Area : null;
        if (next is not { } field)
            return new($"Thanks{name}, that's everything we need. One of our team will call you shortly with options that fit.",
                QualifyStatus.Qualified, null, timeframe, budget, area, 0, false, true, null);

        var answered = (timeframe is null ? 0 : 1) + (budget is null ? 0 : 1) + (area is null ? 0 : 1);
        var question = $"Question {answered + 1} of 3: {Question(ws, field)}";
        var opening = s.Asking is null
            ? $"Thanks{name}! A few quick questions so the right person calls you. "
            : learned ? "Thanks! " : "Sorry, I didn't catch that. ";
        return new(opening + question, QualifyStatus.Asking, field, timeframe, budget, area, misses, false, false, null);
    }

    private static TexterTurn Handoff(string name, string? timeframe, string? budget, string? area, int misses, string reason) =>
        new($"Thanks{name}. I've passed this to a member of our team, who will reply here shortly.",
            QualifyStatus.HandedOver, null, timeframe, budget, area, misses, true, false, reason);

    /// One line, no longer than MaxAnswer, never a masked placeholder.
    public static string? Clean(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return null;
        var t = Regex.Replace(answer, @"\s+", " ").Trim().Trim('"', '\'', '.', ',', ';');
        if (t.Length == 0 || t.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
        if (t.Contains("[customer]", StringComparison.OrdinalIgnoreCase) || t.Contains("[email]") || t.Contains("[link]")) return null;
        return t.Length <= MaxAnswer ? t : t[..(MaxAnswer - 1)] + "…";
    }

    /// The line added to the lead's notes when the texter finishes or hands over.
    public static string Note(string? timeframe, string? budget, string? area, string? reason) =>
        $"AI texter: when: {timeframe ?? "not given"}; budget: {budget ?? "not given"}; area: {area ?? "not given"}" +
        (reason is null ? "." : $". Handed to a person: {reason}");
}

/// The same reading without a model: patterns for the handoff signals and the answers. Used when AI is off, over its
/// hourly cap or failing; the handoff signals are also checked on every AI reading, so a model can't talk them away.
public static partial class TexterExtract
{
    public static TexterReading Read(string text, TexterField? asking)
    {
        var t = text.Trim();
        var (category, _, mood) = RulesAnalyzer.Labels(t);
        if (category == MessageCategory.Complaint && mood is MessageMood.Neutral or MessageMood.Positive) mood = MessageMood.Negative;
        var unsure = UnsurePattern().IsMatch(t) && t.Length <= 40;

        var timeframe = TimeframePattern().Match(t) is { Success: true } tm ? tm.Value : null;
        var budget = BudgetPattern().Match(t) is { Success: true } bm ? bm.Value : null;
        // A short reply that answers just one of them says more in full ("hopefully by March next year").
        if (t.Length <= 50 && !t.Contains('?') && (timeframe is null) != (budget is null))
        {
            if (timeframe is not null) timeframe = t;
            else budget = t;
        }
        string? area = PostcodePattern().Match(t) is { Success: true } pm ? pm.Value : AreaAfterPreposition(t);
        // A short reply to the area question that isn't a date or an amount is taken as the area itself.
        if (asking == TexterField.Area && area is null && timeframe is null && budget is null && !unsure
            && t.Length is >= 2 and <= 40 && t.Any(char.IsLetter) && !t.Contains('?') && !GreetingPattern().IsMatch(t))
            area = t;
        // "Not sure yet" answers the question that was asked.
        if (unsure && asking is { } f)
        {
            if (f == TexterField.Timeframe) timeframe ??= "Not sure yet";
            else if (f == TexterField.Budget) budget ??= "Not sure yet";
            else area ??= "Not sure yet";
        }
        return new(timeframe, budget, area, mood, WantsPerson(t), PriceQuestion(t), LegalOrSafety(t), "rules");
    }

    public static bool WantsPerson(string t) => PersonPattern().IsMatch(t);

    /// A question about the business's own prices or fees. Stating one's own budget is not one.
    public static bool PriceQuestion(string t) =>
        FeeQuestionPattern().IsMatch(t) || (t.Contains('?') && PriceWordPattern().IsMatch(t));

    public static bool LegalOrSafety(string t) => HumanReview.LegalPattern().IsMatch(t) || HumanReview.SafetyPattern().IsMatch(t);

    /// "in Clapham", "around North Leeds"; never "in March" or "in Spring".
    private static string? AreaAfterPreposition(string t)
    {
        foreach (Match m in AreaPattern().Matches(t))
        {
            var place = m.Groups["place"].Value;
            if (!TimeframePattern().IsMatch(place)) return place;
        }
        return null;
    }

    [GeneratedRegex(@"\b(speak|talk|chat)\s+(to|with)\s+(someone|somebody|a\s+(real\s+)?(person|human|agent)|an\s+agent|the\s+(agent|manager|team))\b|\b(real\s+person|a\s+human|call\s+me|ring\s+me|phone\s+me|give\s+me\s+a\s+(call|ring)|can\s+(someone|somebody|you)\s+(call|ring|phone))\b", RegexOptions.IgnoreCase)]
    private static partial Regex PersonPattern();

    [GeneratedRegex(@"\b(how\s+much|what('s|\s+is|\s+are)\s+(the\s+|your\s+)?(fees?|commission|charges?|costs?)|your\s+(fees?|commission|rates?|charges?)|do\s+you\s+charge|valuation\s+fee|agency\s+fee)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FeeQuestionPattern();

    [GeneratedRegex(@"\b(price|prices|fee|fees|commission|cost|costs|charge)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriceWordPattern();

    [GeneratedRegex(@"\b(asap|as\s+soon\s+as\s+possible|right\s+away|straight\s+away|immediately|urgently|(this|next)\s+(week|month|year|spring|summer|autumn|fall|winter)|in\s+(a|one|two|three|four|five|six|\d{1,2})\s+(weeks?|months?|years?)|\d{1,2}\s*(-|to)?\s*\d{0,2}\s*(weeks?|months?|years?)|within\s+\w+(\s+\w+)?|(january|february|march|april|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sept?|oct|nov|dec)\b|in\s+may|may\s+20\d\d|spring|summer|autumn|winter|christmas|new\s+year|20\d\d|no\s+rush|no\s+hurry|just\s+(looking|browsing)|flexible)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimeframePattern();

    [GeneratedRegex(@"[£$€]\s?\d[\d,.]*\s?(k|m|million|thousand)?|\b\d[\d,.]*\s?(k|m|million|thousand|grand)\b|\b\d{3},\d{3}\b|\b\d+\s?(pcm|pw|per\s+month|a\s+month|per\s+week)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BudgetPattern();

    [GeneratedRegex(@"\b[A-Z]{1,2}\d[A-Z\d]?\s?\d[A-Z]{2}\b|\b[A-Z]{1,2}\d{1,2}[A-Z]?\b")]
    private static partial Regex PostcodePattern();

    [GeneratedRegex(@"\b(in|around|near|close\s+to|looking\s+at)\s+(?<place>[A-Z][\w'-]+(\s+[A-Z][\w'-]+){0,2})")]
    private static partial Regex AreaPattern();

    [GeneratedRegex(@"\b(not\s+sure|don'?t\s+know|no\s+idea|undecided|haven'?t\s+decided|tbc)\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnsurePattern();

    [GeneratedRegex(@"^(hi|hello|hey|ok|okay|thanks|thank\s+you|yes|no|sure|great|cool)\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex GreetingPattern();
}
