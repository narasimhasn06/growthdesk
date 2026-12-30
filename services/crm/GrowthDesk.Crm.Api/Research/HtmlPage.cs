using System.Net;
using System.Text;
using GrowthDesk.Crm.Api.Content;

namespace GrowthDesk.Crm.Api.Research;

/// Day 35: what a web page says without running its scripts, which is how a simple robot sees it. A small reader of our own instead of a
/// package: it needs a few tags, never throws on broken HTML, and goes through the text once.
public sealed class HtmlPage
{
    public const int MaxLines = 1500, MaxLine = 500, MaxLinks = 500;

    public string? Title { get; private set; }
    public string? Description { get; private set; }
    public string? Robots { get; private set; }
    public string? Canonical { get; private set; }
    public string? Lang { get; private set; }
    public string? BaseHref { get; private set; }
    public bool Viewport { get; private set; }
    public bool OgTitle { get; private set; }
    public bool StructuredData { get; private set; }
    public List<string> H1 { get; } = [];
    public int Images { get; private set; }
    public List<string> ImagesWithoutAlt { get; } = [];
    public List<string> Links { get; } = [];
    public List<string> Lines { get; } = [];      // the visible text, a block a line

    public int Words => Lines.Sum(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);

    /// These don't end a line; every other tag does.
    private static readonly HashSet<string> Inline = new(StringComparer.OrdinalIgnoreCase)
        { "a", "abbr", "b", "bdi", "code", "del", "em", "font", "i", "img", "ins", "kbd", "label", "mark", "q", "s", "small", "span", "strong", "sub", "sup", "time", "u", "wbr" };
    /// Their content is no text of the page. An svg can have a title of its own, which isn't the page's.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template", "svg", "textarea", "iframe" };

    public static HtmlPage Parse(string html)
    {
        var page = new HtmlPage();
        var text = new StringBuilder();
        StringBuilder? h1 = null;
        var head = false;
        var i = 0;
        while (i < html.Length)
        {
            if (html[i] != '<' || i + 1 >= html.Length)
            {
                var next = html.IndexOf('<', i + 1);
                if (next < 0) next = html.Length;
                if (!head) Add(html.AsSpan(i, next - i));
                i = next;
                continue;
            }
            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0) { i = After(html, "-->", i + 4); continue; }
            var close = html[i + 1] == '/';
            var at = close ? i + 2 : i + 1;
            if (at >= html.Length || !char.IsAsciiLetter(html[at]))
            {
                if (close || html[i + 1] is '!' or '?') { i = After(html, ">", i + 1); continue; }
                if (!head) Add("<");   // "a < b" is text
                i++;
                continue;
            }
            var end = at;
            while (end < html.Length && !char.IsWhiteSpace(html[end]) && html[end] is not ('>' or '/')) end++;
            var tag = html[at..end].ToLowerInvariant();
            var attributes = Attributes(html, ref end);
            i = end;
            if (!Inline.Contains(tag)) Flush();
            if (close)
            {
                if (tag == "head") head = false;
                if (tag == "h1" && h1 is not null) { page.H1.Add(Squeeze(h1.ToString())); h1 = null; }
                continue;
            }
            switch (tag)
            {
                case "html": page.Lang ??= Value("lang"); break;
                case "head": head = true; break;
                case "body": head = false; break;
                case "base": page.BaseHref ??= Value("href"); break;
                case "title":
                    var stop = Find(html, "</title", i);
                    page.Title ??= Squeeze(WebUtility.HtmlDecode(html[i..stop]));
                    i = stop;
                    break;
                case "meta": Meta(); break;
                case "link" when Has("rel", "canonical"): page.Canonical ??= Value("href"); break;
                case "h1": h1 = new(); break;
                case "a" when Value("href") is { Length: > 0 and <= 1000 } href && page.Links.Count < MaxLinks: page.Links.Add(href); break;
                case "img":
                    page.Images++;
                    if (attributes.TryGetValue("alt", out var alt)) h1?.Append(' ').Append(alt);
                    else if (Value("role") is not ("presentation" or "none") && Value("aria-hidden") != "true") page.ImagesWithoutAlt.Add(ContentRules.Cut(Value("src") ?? "", 200));
                    break;
            }
            if (!Skipped.Contains(tag)) continue;
            if (tag == "script" && Value("type")?.Contains("ld+json", StringComparison.OrdinalIgnoreCase) == true) page.StructuredData = true;
            i = Find(html, "</" + tag, i);

            string? Value(string name) => attributes.TryGetValue(name, out var v) ? v.Trim() : null;
            bool Has(string name, string word) => (Value(name) ?? "").Split(' ').Contains(word, StringComparer.OrdinalIgnoreCase);
            void Meta()
            {
                var content = Value("content") ?? "";
                switch ((Value("name") ?? Value("property") ?? "").ToLowerInvariant())
                {
                    case "description": page.Description ??= Squeeze(content); break;
                    case "robots" or "googlebot": page.Robots = page.Robots is null ? content : $"{page.Robots}, {content}"; break;
                    case "viewport": page.Viewport = true; break;
                    case "og:title": page.OgTitle = content.Length > 0; break;
                }
            }
        }
        Flush();
        if (h1 is not null) page.H1.Add(Squeeze(h1.ToString()));
        return page;

        void Add(ReadOnlySpan<char> raw)
        {
            text.Append(raw);
            h1?.Append(WebUtility.HtmlDecode(raw.ToString()));
        }
        void Flush()
        {
            if (text.Length == 0) return;
            var line = Squeeze(WebUtility.HtmlDecode(text.ToString()));
            text.Clear();
            if (line.Length > 0 && page.Lines.Count < MaxLines) page.Lines.Add(ContentRules.Cut(line, MaxLine));
        }
    }

    /// From the end of the tag's name to behind its ">". The first of two equal attributes counts, as in a browser.
    private static Dictionary<string, string> Attributes(string s, ref int i)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (i < s.Length)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '/')) i++;
            if (i >= s.Length) break;
            if (s[i] == '>') { i++; break; }
            var start = i++;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('=' or '>' or '/')) i++;
            var name = s[start..i];
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            var value = "";
            if (i < s.Length && s[i] == '=')
            {
                i++;
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i < s.Length && s[i] is '"' or '\'')
                {
                    var quote = s.IndexOf(s[i], i + 1);
                    if (quote < 0) quote = s.Length;
                    value = s[(i + 1)..quote];
                    i = Math.Min(quote + 1, s.Length);
                }
                else
                {
                    start = i;
                    while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '>') i++;
                    value = s[start..i];
                }
            }
            if (found.Count < 60) found.TryAdd(name, WebUtility.HtmlDecode(value).Replace("\0", ""));
        }
        return found;
    }

    private static int Find(string s, string what, int from) => s.IndexOf(what, from, StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? at : s.Length;
    private static int After(string s, string what, int from) => from >= s.Length ? s.Length : Math.Min(s.Length, Find(s, what, from) + what.Length);

    /// One space between words. Postgres takes no \0.
    internal static string Squeeze(string s) => string.Join(' ', s.Replace("\0", "").Replace("\u00ad", "").Replace("\u200b", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
