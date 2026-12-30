using System.Text.Encodings.Web;
using System.Text.Json;
using GrowthDesk.Crm.Api.Content;

namespace GrowthDesk.Crm.Api.Research;

/// One page of a competitor, this week. Since: the earlier reading it was compared with; null on the first reading, when there is nothing to
/// compare. Now: the page's lines on a first reading, for the AI. Problem: it could not be read, so nothing is said about it.
public sealed record RivalPage(Guid RivalId, string Rival, string Url, DateOnly? Since, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Now, string? Problem);

/// What the summary says. Quote is the whole line of the page that proves it; Kind says whether that line is new, gone, or simply there.
public sealed record RivalPoint(string Rival, string Url, string Kind, string Quote, string Says);

/// Day 35: the competitor watch without a network, a database or an AI.
public static class RivalRules
{
    public const int MaxRivals = 10, MaxPages = 3, MaxChanges = 30, MaxNow = 40, MaxSays = 200, MaxPoints = 8, WeeksKept = 26, Hour = 7;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Save<T>(IReadOnlyList<T> list) => JsonSerializer.Serialize(list, Json);
    public static List<T> Read<T>(string json) => json.Length == 0 ? [] : JsonSerializer.Deserialize<List<T>>(json, Json) ?? [];

    /// The lines worth keeping of a page: each once, in their order, without single signs.
    public static List<string> Lines(HtmlPage page) => [.. page.Lines.Where(l => l.Count(char.IsLetterOrDigit) >= 3).Distinct()];

    /// Lines that came and lines that went. A line that only moved is no change.
    public static (List<string> Added, List<string> Removed) Compare(IReadOnlyList<string> before, IReadOnlyList<string> now)
    {
        var (old, current) = (before.Select(Plain).ToHashSet(), now.Select(Plain).ToHashSet());
        return ([.. now.Where(l => !old.Contains(Plain(l))).Take(MaxChanges)], [.. before.Where(l => !current.Contains(Plain(l))).Take(MaxChanges)]);
    }

    /// The line that proves a quote, or null. The AI only gives words; where they stand and whether they are new is looked up here.
    public static (RivalPage Page, string Kind, string Line)? Proof(IEnumerable<RivalPage> pages, string quote)
    {
        var words = Plain(quote).Trim('"', '\'', ' ');
        if (words.Count(char.IsLetterOrDigit) < 3) return null;
        foreach (var p in pages)
            foreach (var (kind, lines) in new[] { ("New", p.Added), ("Gone", p.Removed), ("There", p.Now) })
                if (lines.FirstOrDefault(l => Plain(l).Contains(words)) is { } line) return (p, kind, line);
        return null;
    }

    /// Curly or straight quotes, long or short dashes, capitals: the same words.
    private static string Plain(string s) => HtmlPage.Squeeze(s.Replace('’', '\'').Replace('‘', '\'').Replace('“', '"').Replace('”', '"').Replace('–', '-').Replace('—', '-')).ToLowerInvariant();

    public static bool IsDue(DateTime local) => local.DayOfWeek != DayOfWeek.Monday || local.Hour >= Hour;
    public static bool HasNews(IEnumerable<RivalPage> pages) => pages.Any(p => p.Added.Count + p.Removed.Count + p.Now.Count > 0);
}
