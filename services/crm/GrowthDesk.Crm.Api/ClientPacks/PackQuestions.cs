using System.Globalization;
using System.Text.RegularExpressions;

namespace GrowthDesk.Crm.Api.ClientPacks;

public sealed record Option(string Key, string Label);
/// Kind: "text", "number", "choice" or "many". Why: what the answer is used for, so that nobody asks without a reason.
public sealed record Question(string Key, string Kind, string Text, string Why, IReadOnlyList<Option> Options);
public sealed record QuestionGroup(string Title, IReadOnlyList<Question> Questions);

/// Day 37: the discovery questionnaire. The blank copy in docs/client-packs/discovery-questionnaire.md holds the same questions (a test compares them).
public static partial class PackQuestions
{
    public const int MaxText = 600, MaxClient = 120;
    public const decimal MaxNumber = 10_000_000;

    private static Question Text(string key, string text, string why) => new(key, "text", text, why, []);
    private static Question Number(string key, string text, string why) => new(key, "number", text, why, []);
    private static Question Choice(string key, string text, string why, params (string Key, string Label)[] options) => new(key, "choice", text, why, [.. options.Select(o => new Option(o.Key, o.Label))]);
    private static Question Many(string key, string text, string why, params (string Key, string Label)[] options) => new(key, "many", text, why, [.. options.Select(o => new Option(o.Key, o.Label))]);

    public static readonly IReadOnlyList<QuestionGroup> Groups =
    [
        new("The business",
        [
            Text("business", "What do you sell, and to whom?", "Sets the scene for everything else."),
            Choice("country", "Where are most of your customers?", "Message prices and texting rules depend on it.",
                ("GB", "United Kingdom"), ("US", "United States"), ("AE", "United Arab Emirates"), ("IN", "India"), ("other", "Somewhere else")),
            Number("people", "How many people will work with the system?", "Some tools charge for each person."),
            Text("goal", "What should be different three months from now?", "The report opens with it."),
            Text("success", "How will you see that it worked?", "One number to compare before and after."),
        ]),
        new("How it runs today",
        [
            Choice("crm", "Do you have a CRM?", "Decides whether the new system has to bring one.",
                ("none", "No, or only a spreadsheet"), ("keep", "Yes, and it stays"), ("replace", "Yes, but it should go")),
            Text("tools", "Which tools do you pay for now, and what do they cost?", "Shows what the new system can replace."),
            Text("slow", "Which work takes the most time every week?", "The first thing to automate."),
            Text("lost", "Where do enquiries get lost?", "Often the quickest gain."),
        ]),
        new("What it should do",
        [
            Many("needs", "Which of these do you need?", "The comparison and the checklist follow it.",
                ("capture", "Collect enquiries from every source"), ("followup", "Follow up by itself"), ("inbox", "One inbox for the team"),
                ("whatsapp", "WhatsApp"), ("sms", "Text messages"), ("email", "Email"), ("voice", "An AI that answers calls"),
                ("aireplies", "AI-written replies"), ("payments", "Payments"), ("reports", "Reports")),
            Text("languages", "In which languages do you write to customers?", "Templates and AI replies are made for each language."),
            Choice("approval", "May an AI reply go out without a person reading it?", "Decides whether an approval step is needed.",
                ("all", "No, a person approves each one"), ("some", "Only simple ones"), ("none", "Yes")),
        ]),
        new("Volumes in a normal month",
        [
            Number("runs", "How many events start an automation (enquiries, orders, bookings)?", "Automation tools charge by it."),
            Number("steps", "How many actions does one of them trigger, on average?", "Zapier and Make count each action."),
            Number("emails", "How many emails go out?", "Cost of sending."),
            Number("sms", "How many text messages go out?", "Cost of sending."),
            Number("waTemplates", "How many WhatsApp reminders and confirmations?", "Meta charges for each one."),
            Number("waMarketing", "How many WhatsApp offers and newsletters?", "Meta's highest price."),
            Number("waReplies", "How many WhatsApp replies to customers?", "Free up to 1,000 a month, then charged."),
            Number("voiceMinutes", "How many minutes of calls would the AI answer?", "Charged by the minute."),
            Number("aiMessages", "How many messages would the AI read or write?", "Cost of the AI model."),
        ]),
        new("Data and rules",
        [
            Choice("hosting", "Where may your customers' data be stored?", "Rules out tools that only run in their own cloud.",
                ("any", "With a known cloud provider is fine"), ("own", "Only on servers and accounts we control")),
            Text("sensitive", "Do you hold sensitive data (health, money, children), and which rules apply?", "To be cleared before anything is built."),
            Choice("consent", "Do you have a record of who agreed to marketing messages?", "Without it, offers can't be sent to old contacts.",
                ("yes", "Yes, for everyone"), ("partly", "For some"), ("no", "No")),
        ]),
        new("People, money and time",
        [
            Choice("keeper", "Who looks after the system afterwards?", "Decides how technical it may be.",
                ("nobody", "Nobody with technical knowledge"), ("someone", "Someone who likes tools"), ("developer", "Our own developer"), ("freelancer", "The person who builds it, by agreement")),
            Number("budget", "What may it cost each month, in US dollars, without the building?", "Compared with each estimate."),
            Text("deadline", "Is there a date that it has to be ready for?", "Decides what comes first."),
            Text("decider", "Who decides, and who else has to agree? (Roles, no names)", "Saves a second round."),
        ]),
    ];

    public static readonly IReadOnlyDictionary<string, Question> All = Groups.SelectMany(g => g.Questions).ToDictionary(q => q.Key);

    /// Null when the answer can be stored; otherwise what is wrong with it.
    public static string? Problem(string key, string? value)
    {
        if (!All.TryGetValue(key, out var q)) return "This question doesn't exist.";
        var v = value?.Trim() ?? "";
        if (v.Length == 0) return null;
        return q.Kind switch
        {
            "number" => ReadNumber(v) is null ? "Use a whole number from 0 to 10,000,000." : null,
            "choice" => q.Options.Any(o => o.Key == v) ? null : "Choose one of the answers.",
            "many" => v.Split(',').All(x => q.Options.Any(o => o.Key == x)) ? null : "Choose from the list.",
            _ => TextProblem(v),
        };
    }

    public static string? TextProblem(string v) => v.Length > MaxText ? $"Use at most {MaxText} characters."
        : LooksSecret(v) ? "This looks like a key or a password. Write down where it is kept, not the key itself." : null;

    public static decimal? ReadNumber(string v) =>
        decimal.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= MaxNumber ? n : null;

    /// A long run of letters and digits, a known key prefix, or "password: ...". Web and email addresses are fine.
    public static bool LooksSecret(string text)
    {
        if (Password().IsMatch(text)) return true;
        foreach (var word in text.Split([' ', '\n', '\r', '\t', ',', ';', '"', '\'', '(', ')', '='], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Prefix().IsMatch(word)) return true;
            if (word.Contains("://", StringComparison.Ordinal) || word.Contains('@')) continue;
            if (word.Length >= 24 && word.Any(char.IsAsciiDigit) && word.Any(char.IsAsciiLetter) && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '+' or '/' or ':')) return true;
        }
        return false;
    }

    [GeneratedRegex(@"\b(password|passwort|passcode|pwd|secret|api[ _-]?key|token)\s*(is|[:=])\s*(?=\S*\d)\S{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Password();

    [GeneratedRegex(@"^(xkeysib-|sk-|sk_|pk_live|rzp_|ghp_|github_pat_|xox[abp]-|shpat_|shpss_|AIza|EAA)[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();
}

/// The answers of one pack, for the rules.
public sealed class PackAnswers(IReadOnlyDictionary<string, string> values)
{
    public string Get(string key) => values.GetValueOrDefault(key, "");
    public bool Has(string key) => Get(key).Length > 0;
    public decimal Number(string key) => PackQuestions.ReadNumber(Get(key)) ?? 0;
    public bool Needs(string need) => Get("needs").Split(',').Contains(need);
    public string Label(string key) => PackQuestions.All[key].Options.FirstOrDefault(o => o.Key == Get(key))?.Label ?? Get(key);
}
