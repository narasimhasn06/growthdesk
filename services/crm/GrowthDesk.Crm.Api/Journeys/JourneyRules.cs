using System.Text.Json;
using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Journeys;

/// The values a journey message can use, filled in when the step runs.
public sealed record JourneyContext(string FirstName, string LastName, string Workspace, string Owner, string LeadTitle,
    string Stage, string ReviewLink);

/// Day 9: the pure parts of journeys, so tests can pin them: placeholders, the channel a "Best" step uses, birthdays,
/// and the checks a journey must pass before it is saved.
public static partial class JourneyRules
{
    public const int MaxSteps = 6;
    public const int MaxDelayMinutes = 60 * 24 * 60;   // 60 days
    public const int MaxBody = 1000;                   // SMS-friendly; email bodies are short notes too

    /// Every placeholder a message can use, with what it becomes.
    public static readonly IReadOnlyDictionary<string, string> Placeholders = new Dictionary<string, string>
    {
        ["first_name"] = "The contact's first name",
        ["last_name"] = "The contact's last name",
        ["workspace"] = "The business name",
        ["owner"] = "The first name of the lead's owner, or \"our team\"",
        ["lead_title"] = "The lead's title",
        ["stage"] = "The lead's stage",
        ["review_link"] = "The workspace's review link (Journeys page)",
    };

    [GeneratedRegex(@"\{([a-z_]+)\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"^[a-z0-9_]{1,120}$")]
    private static partial Regex TemplateNamePattern();

    [GeneratedRegex(@"^[a-z]{2,3}(_[A-Z]{2})?$")]
    private static partial Regex LanguagePattern();

    public static string Value(JourneyContext c, string name) => name switch
    {
        "first_name" => c.FirstName,
        "last_name" => c.LastName,
        "workspace" => c.Workspace,
        "owner" => c.Owner,
        "lead_title" => c.LeadTitle,
        "stage" => c.Stage,
        "review_link" => c.ReviewLink,
        _ => "{" + name + "}",
    };

    /// "Hi {first_name}" → "Hi Olivia". Unknown names are left as they are (saving refuses them anyway).
    public static string Render(string text, JourneyContext c) =>
        PlaceholderPattern().Replace(text, m => Placeholders.ContainsKey(m.Groups[1].Value) ? Value(c, m.Groups[1].Value) : m.Value);

    public static IReadOnlyList<string> Unknown(string? text) => text is null ? [] :
        PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Value).Where(n => !Placeholders.ContainsKey(n)).Distinct().ToList();

    /// The template's body values, in order, as the JSON array the outbox stores: "first_name,workspace" → ["Olivia","Harbourline"].
    public static string? TemplateValues(string? names, JourneyContext c)
    {
        var list = SplitNames(names);
        if (list.Count == 0) return null;
        return JsonSerializer.Serialize(list.Select(n => string.IsNullOrWhiteSpace(Value(c, n)) ? "-" : Value(c, n)).ToList());
    }

    public static IReadOnlyList<string> SplitNames(string? names) =>
        string.IsNullOrWhiteSpace(names) ? [] : names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// The channel a step sends on. Best: WhatsApp with WhatsApp consent, else SMS with SMS consent, else email; a step
    /// on one channel stays on it (the send check then decides, and a missing consent shows as Blocked).
    public static ConsentChannel PickChannel(JourneyChannel wanted, IReadOnlyDictionary<ConsentChannel, ConsentStatus> consent,
        bool hasPhone, bool hasEmail)
    {
        bool Granted(ConsentChannel ch) => consent.TryGetValue(ch, out var s) && s == ConsentStatus.Granted;
        return wanted switch
        {
            JourneyChannel.Email => ConsentChannel.Email,
            JourneyChannel.Sms => ConsentChannel.Sms,
            JourneyChannel.WhatsApp => ConsentChannel.WhatsApp,
            _ when hasPhone && Granted(ConsentChannel.WhatsApp) => ConsentChannel.WhatsApp,
            _ when hasPhone && Granted(ConsentChannel.Sms) => ConsentChannel.Sms,
            _ when hasEmail => ConsentChannel.Email,
            _ => hasPhone ? ConsentChannel.Sms : ConsentChannel.Email,
        };
    }

    /// Is today their birthday? 29 February counts on 28 February in other years.
    public static bool IsBirthday(DateOnly birthday, DateOnly today)
    {
        if (birthday.Month == today.Month && birthday.Day == today.Day) return true;
        return birthday is { Month: 2, Day: 29 } && today is { Month: 2, Day: 28 } && !DateTime.IsLeapYear(today.Year);
    }

    /// The first name of the person who owns the lead, for "{owner} will call you".
    public static string OwnerName(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? "our team" : displayName.Trim().Split(' ')[0];

    /// A step's problems, keyed like the API's validation errors ("steps[1].body").
    public static Dictionary<string, string[]> CheckStep(int i, JourneyAction action, JourneyChannel channel, int delay,
        string? subject, string? body, string? template, string? language, string? templateParams)
    {
        var p = new Dictionary<string, string[]>();
        var at = $"steps[{i}]";
        if (delay is < 0 or > MaxDelayMinutes) p[$"{at}.delayMinutes"] = ["Wait from 0 minutes to 60 days."];
        var text = body?.Trim() ?? "";
        if (text.Length is < 1 or > MaxBody) p[$"{at}.body"] = [$"Write the {(action == JourneyAction.NotifyTeam ? "note for the team" : "message")} in up to {MaxBody} characters."];
        var unknown = Unknown(body).Concat(Unknown(subject)).Distinct().ToList();
        if (unknown.Count > 0)
            p[$"{at}.body"] = [$"Unknown placeholder {string.Join(", ", unknown.Select(u => "{" + u + "}"))}. Use {string.Join(", ", Placeholders.Keys.Select(k => "{" + k + "}"))}."];
        if ((subject?.Trim().Length ?? 0) > 200) p[$"{at}.subject"] = ["Use up to 200 characters."];
        if (action == JourneyAction.Message && !string.IsNullOrWhiteSpace(template))
        {
            if (channel is JourneyChannel.Email or JourneyChannel.Sms)
                p[$"{at}.whatsAppTemplate"] = ["A WhatsApp template only applies to a WhatsApp or Best step."];
            else if (!TemplateNamePattern().IsMatch(template.Trim()))
                p[$"{at}.whatsAppTemplate"] = ["Template names are lower case letters, digits and underscores, as in WhatsApp Manager."];
            if (!LanguagePattern().IsMatch(language?.Trim() ?? ""))
                p[$"{at}.templateLanguage"] = ["Give the template's language code, such as en_GB, en_US or ar."];
            var bad = SplitNames(templateParams).Where(n => !Placeholders.ContainsKey(n)).ToList();
            if (bad.Count > 0 || SplitNames(templateParams).Count > 5)
                p[$"{at}.templateParams"] = [$"Up to 5 placeholder names, comma separated, from: {string.Join(", ", Placeholders.Keys)}."];
        }
        return p;
    }

    /// "Wait 3 days", "Straight away".
    public static string DelayLabel(int minutes) => minutes switch
    {
        0 => "Straight away",
        < 60 => $"After {minutes} minute{(minutes == 1 ? "" : "s")}",
        < 1440 when minutes % 60 == 0 => $"After {minutes / 60} hour{(minutes == 60 ? "" : "s")}",
        _ when minutes % 1440 == 0 => $"After {minutes / 1440} day{(minutes == 1440 ? "" : "s")}",
        _ => $"After {minutes} minutes",
    };
}
