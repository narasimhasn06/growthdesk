using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Content;

/// One shot of a video script: how long, what the camera sees, what is said, and the words on the screen.
public sealed record ContentScene(int Seconds, string Shot, string Say, string OnScreen);

/// The words of one post, from the AI or from a person.
public sealed record ContentText(string Topic, string Caption, string Hashtags, IReadOnlyList<ContentScene> Script);

/// Day 33: the content calendar without a database or an AI: dates, lengths, and what may not be in a post.
public static partial class ContentRules
{
    public const int MaxSlots = 14, MaxFacts = 4000, MaxTheme = 200, MaxTopic = 160, MaxHashtags = 5, MaxWish = 300;
    public const int MinHour = 6, MaxHour = 22, WeeksAhead = 8, WeeksBack = 52;
    public const int MinScenes = 2, MaxScenes = 8, MinSeconds = 12, MaxSeconds = 60, MaxSceneText = 300;
    public const double WordsPerSecond = 3.0;   // a brisk speaker; the AI is asked for 2.3
    public const int MaxAttempts = 3;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);   // a write cut off by a restart is taken again after this
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// The date of a slot in the week that starts on this Monday; Sunday is the last day.
    public static DateOnly DayIn(DateOnly monday, int dayOfWeek) => monday.AddDays((dayOfWeek + 6) % 7);

    /// Null when the week can be planned.
    public static string? WeekProblem(DateOnly week, DateOnly today) =>
        week.DayOfWeek != DayOfWeek.Monday ? "A week starts on a Monday."
        : week < Monday(today) ? "That week is over."
        : week > Monday(today).AddDays(7 * WeeksAhead) ? $"Plan at most {WeeksAhead} weeks ahead." : null;

    /// Our own limits, inside those of the channels.
    public static int MaxCaption(ContentChannel c) => c switch
    {
        ContentChannel.LinkedIn => 1300,
        ContentChannel.YouTube => 500,
        ContentChannel.TikTok => 500,
        _ => 900,
    };

    public static bool Fits(ContentChannel c, ContentFormat f) =>
        f == ContentFormat.Video || c is ContentChannel.Instagram or ContentChannel.Facebook or ContentChannel.LinkedIn;

    public static string? SlotProblem(ContentSlot s) =>
        s.Day is < 0 or > 6 ? "Choose a day of the week."
        : s.Hour is < MinHour or > MaxHour ? "Choose an hour between 6am and 10pm."
        : !Enum.IsDefined(s.Channel) || !Enum.IsDefined(s.Format) ? "Choose a channel and a format."
        : !Fits(s.Channel, s.Format) ? $"{s.Channel} takes videos only."
        : s.Language is not ("en" or "ar") ? "Choose English or Arabic."
        : s.Theme.Trim().Length is < 5 or > MaxTheme ? "Give every slot a theme of 5 to 200 characters." : null;

    /// "home, #Selling tips" → "#home #Sellingtips". Letters and digits of any alphabet; each tag once. Arabic has no capitals to show
    /// where a word starts, so its words are joined with an underscore.
    public static string Tags(IEnumerable<string> raw) => string.Join(' ', raw
        .SelectMany(t => t.Split(['#', ',', '\n'], StringSplitOptions.RemoveEmptyEntries))
        .Select(t => NotTag().Replace(Arabic().IsMatch(t) ? Spaces().Replace(t.Trim(), "_") : t, "")).Where(t => t.Length is > 1 and <= 40)
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxHashtags).Select(t => "#" + t));

    public static int Seconds(IReadOnlyList<ContentScene> script) => script.Sum(s => s.Seconds);

    /// What a person may not save either: empty, or too long for the channel.
    public static string? ShapeProblem(ContentText t, ContentChannel channel, ContentFormat format)
    {
        if (t.Topic.Length is 0 or > MaxTopic) return $"Give the post a topic of at most {MaxTopic} characters.";
        if (t.Caption.Length == 0) return "The caption is empty.";
        if (t.Caption.Length > MaxCaption(channel)) return $"The caption has {t.Caption.Length} characters; {channel} gets at most {MaxCaption(channel)}.";
        if (format == ContentFormat.Post) return t.Script.Count > 0 ? "Only a video has a script." : null;
        if (t.Script.Count is < MinScenes or > MaxScenes) return $"A script has {MinScenes} to {MaxScenes} scenes.";
        if (t.Script.Any(s => s.Seconds is < 1 or > 30)) return "A scene lasts 1 to 30 seconds.";
        if (t.Script.Any(s => s.Shot.Length == 0)) return "Say for every scene what is seen.";
        if (t.Script.Any(s => s.Shot.Length > MaxSceneText || s.Say.Length > MaxSceneText || s.OnScreen.Length > MaxSceneText))
            return $"Keep each part of a scene under {MaxSceneText} characters.";
        return Seconds(t.Script) is < MinSeconds or > MaxSeconds ? $"The video lasts {Seconds(t.Script)} seconds; make it {MinSeconds} to {MaxSeconds}." : null;
    }

    /// What the AI's text may not have on top of that. A person's own words are not held back by these.
    public static string? Problem(ContentText t, ContentChannel channel, ContentFormat format, string language, string facts)
    {
        if (ShapeProblem(t, channel, format) is { } shape) return shape;
        var all = Words(t);
        if (language == "ar" && !Arabic().IsMatch(t.Caption)) return "The caption should be in Arabic.";
        if (language == "en" && Arabic().IsMatch(t.Caption)) return "The caption should be in English.";
        if (ClaimProblem(all, facts, "the facts about the business") is { } claim) return claim;
        foreach (var (s, i) in t.Script.Select((s, i) => (s, i + 1)))
            if (WordCount(s.Say) > Math.Ceiling(s.Seconds * WordsPerSecond)) return $"Scene {i} has more words than can be said in {s.Seconds} seconds.";
        return null;
    }

    /// Links, gaps, promises, and figures that the proof doesn't have. Day 34 uses it for clips, where the spoken words are the proof.
    internal static string? ClaimProblem(string all, string proof, string proofName)
    {
        if (PiiMask.LinkPattern().IsMatch(all) || all.Contains('@')) return "It has a link or an address, and nobody has checked where it leads.";
        if (Placeholder().Match(all) is { Success: true } gap) return $"It still has a gap to fill in: {gap.Value}";
        if (Promise().Match(all) is { Success: true } promise) return $"“{promise.Value}” is a promise the business may not be able to keep.";
        var invented = NewFigures(all, DraftChecker.Figures(proof));
        return invented.Count > 0 ? $"{string.Join(", ", invented)} isn't in {proofName}." : null;
    }

    /// Whole numbers up to 10 may be the writer's own ("3 things to check"), unless they are money or a percentage.
    internal static List<string> NewFigures(string text, HashSet<string> known)
    {
        var money = MoneyOrPercent().Matches(text).SelectMany(m => DraftChecker.Figures(m.Value)).ToHashSet();
        return DraftChecker.Figures(text).Except(known)
            .Where(n => money.Contains(n) || !(int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var small) && small <= 10))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// Gives a scene the seconds its words need. The AI often writes a word or two too many for a short scene; that is no reason to hold a draft.
    public static IReadOnlyList<ContentScene> Stretch(IReadOnlyList<ContentScene> script) =>
        [.. script.Select(s => s with { Seconds = Math.Max(s.Seconds, (int)Math.Ceiling(WordCount(s.Say) / WordsPerSecond)) })];

    public static string Words(ContentText t) =>
        string.Join('\n', new[] { t.Topic, t.Caption, t.Hashtags }.Concat(t.Script.SelectMany(s => new[] { s.Shot, s.Say, s.OnScreen })));

    /// Cut without leaving half an emoji behind: Postgres refuses one.
    public static string Cut(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)];

    private static int WordCount(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static string Save(IReadOnlyList<ContentScene> script) => script.Count == 0 ? "" : JsonSerializer.Serialize(script, Json);
    public static IReadOnlyList<ContentScene> Read(string script) => script.Length == 0 ? [] : JsonSerializer.Deserialize<List<ContentScene>>(script, Json) ?? [];

    [GeneratedRegex(@"[^\p{L}\p{M}\p{Nd}_]")] private static partial Regex NotTag();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\p{IsArabic}")] private static partial Regex Arabic();
    [GeneratedRegex(@"\[[^\]\n]{1,40}\]|\{[^}\n]{1,40}\}|\bXX+\b|\blorem ipsum\b", RegexOptions.IgnoreCase)] private static partial Regex Placeholder();
    [GeneratedRegex(@"\bguarantee[ds]?\b|\brisk[- ]free\b|\b(?:cures?|heals?)\b|\bvet[- ](?:approved|recommended)\b|\bbest price\b|\bnever fails?\b|مضمون|نضمن|ضمان", RegexOptions.IgnoreCase)]
    private static partial Regex Promise();
    [GeneratedRegex(@"(?:[£$€₹%٪]|\b(?:AED|GBP|USD|INR|EUR)\b)\s?[\d.,٬٫]+|[\d.,٬٫]+\s?(?:[£$€₹%٪]|\b(?:AED|GBP|USD|INR|EUR|dirhams?|pounds?|dollars?|rupees?|percent|per cent)\b|درهم|بالمئة|في المئة)", RegexOptions.IgnoreCase)]
    private static partial Regex MoneyOrPercent();
}
