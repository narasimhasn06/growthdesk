using System.Globalization;
using System.Text.Json.Serialization;
using GrowthDesk.Crm.Api.Content;

namespace GrowthDesk.Crm.Api.Research;

[JsonConverter(typeof(JsonStringEnumConverter<Weight>))]
public enum Weight { High, Medium, Low }

/// Something that keeps a site from being found. Evidence is the page's own words or a number, never an opinion. Key stays the same from
/// one check to the next, so that a finding can be new, still there, or fixed.
public sealed record Finding(string Key, Weight Weight, string Page, string Title, string Evidence, string Fix);

/// One page as it was read. From: the page that links to it. Html is null when there was nothing to look at.
public sealed record SeoPage(string Path, int Status, string Url, int Milliseconds, string? From, string? Problem, string? RobotsHeader, HtmlPage? Html);

public sealed record SiteReading(Uri Home, RobotsTxt? Robots, bool HasSitemap, IReadOnlyList<SeoPage> Pages, string? Problem);

/// Day 35: the website check without a network, a database or an AI. The lengths are the usual ones at which search results cut a text; they
/// are advice, not a rule of any search engine.
public static class SeoRules
{
    public const int MaxPages = 10, MaxTitle = 60, MinTitle = 15, MaxDescription = 160, MinDescription = 50, FewWords = 100, SlowMs = 3000;

    public static List<Finding> Check(SiteReading site)
    {
        List<Finding> found = [];
        void Add(string code, Weight weight, string page, string title, string evidence, string fix) =>
            found.Add(new($"{code}|{page}", weight, page, title, ContentRules.Cut(evidence, 400), fix));

        var home = site.Pages.FirstOrDefault(p => p.Path == site.Home.PathAndQuery);
        if (site.Home.Scheme == "http")
            Add("http", Weight.High, "/", "The site is not encrypted", $"The home page ends at {site.Home}", "Get a certificate and send every http address to https.");
        if (site.Robots?.RuleFor("Googlebot", site.Home.PathAndQuery) is { Allow: false } rule)
            Add("robots-blocks", Weight.High, "/", "robots.txt keeps Google away from the home page", $"Disallow: {rule.Path}", "Take this line out of robots.txt, unless nobody should find the site.");
        if (home is { Status: 200 } && !site.HasSitemap)
            Add("sitemap", Weight.Low, "/", "There is no sitemap", site.Robots?.Sitemaps.Count > 0 ? $"robots.txt names {site.Robots.Sitemaps[0]}, and there is no sitemap at it" : $"No sitemap at {new Uri(site.Home, "/sitemap.xml")}",
                "Have your website builder make a sitemap.xml, and name it in robots.txt.");

        foreach (var p in site.Pages)
        {
            var linked = p.From is null ? "" : $", linked from {p.From}";
            // 401, 403 and 429 can be a site that turns robots away, not a broken page
            if (p.Status is 404 or 410 or >= 500)
                Add("broken", p.Status >= 500 || p == home ? Weight.High : Weight.Medium, p.Path, p.Status >= 500 ? "The page fails" : "A link leads to a page that doesn't exist",
                    $"Answer {p.Status}{linked}", p.Status >= 500 ? "Find the error in the website's log." : "Correct the link, or send the old address to the right page.");
            if (p.Html is not { } h || p.Status != 200) continue;

            var robots = string.Join(", ", new[] { h.Robots, p.RobotsHeader }.Where(r => r is not null));
            if (robots.Contains("noindex", StringComparison.OrdinalIgnoreCase) || robots.Split(',').Any(r => r.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)))
            {
                Add("noindex", Weight.High, p.Path, "The page asks search engines to leave it out", h.Robots is not null ? $"robots meta tag: “{h.Robots}”" : $"X-Robots-Tag header: “{p.RobotsHeader}”", "Remove noindex, unless nobody should find this page.");
                continue;   // for a page nobody can find, the rest doesn't matter
            }
            if (string.IsNullOrEmpty(h.Title)) Add("title-missing", Weight.Medium, p.Path, "The page has no title", "No title tag, or an empty one", "Give it a title that says what the page is about.");
            else if (h.Title.Length > MaxTitle) Add("title-long", Weight.Low, p.Path, "The title may be cut off", $"“{h.Title}” ({h.Title.Length} characters)", $"Keep it under about {MaxTitle} characters, with the important words first.");
            else if (h.Title.Length < MinTitle) Add("title-short", Weight.Low, p.Path, "The title says very little", $"“{h.Title}” ({h.Title.Length} characters)", "Say what the page offers, and for whom or where.");
            if (string.IsNullOrEmpty(h.Description)) Add("description-missing", Weight.Medium, p.Path, "The page has no description", "No description meta tag, or an empty one", "Write one or two sentences for the search result.");
            else if (h.Description.Length > MaxDescription) Add("description-long", Weight.Low, p.Path, "The description may be cut off", $"“{h.Description}” ({h.Description.Length} characters)", $"Keep it under about {MaxDescription} characters.");
            else if (h.Description.Length < MinDescription) Add("description-short", Weight.Low, p.Path, "The description says very little", $"“{h.Description}” ({h.Description.Length} characters)", "Use one or two whole sentences.");
            if (h.H1.Count(x => x.Length > 0) == 0) Add("h1-missing", Weight.Medium, p.Path, "The page has no main heading", h.H1.Count > 0 ? "The h1 is empty" : "No h1 tag", "Put the subject of the page in one h1.");
            else if (h.H1.Count > 1) Add("h1-many", Weight.Low, p.Path, "The page has several main headings", string.Join(" · ", h.H1.Select(x => $"“{ContentRules.Cut(x, 80)}”")), "Keep one h1 and make the others h2.");
            if (h.ImagesWithoutAlt.Count > 0)
                Add("alt", Weight.Low, p.Path, "Images without a description", $"{h.ImagesWithoutAlt.Count} of {h.Images}: {string.Join(", ", h.ImagesWithoutAlt.Take(3).Select(Short))}", "Describe each image in its alt text; leave it empty (alt=\"\") for decoration.");
            if (string.IsNullOrEmpty(h.Lang)) Add("lang", Weight.Low, p.Path, "The page doesn't say its language", "No lang on the html tag", "Add it, for example lang=\"en\".");
            if (!h.Viewport) Add("viewport", Weight.Medium, p.Path, "The page isn't set up for phones", "No viewport meta tag", "Add the viewport meta tag and look at the page on a phone.");
            if (CanonicalElsewhere(h.Canonical, p.Url) is { } other) Add("canonical", Weight.Medium, p.Path, "The page points search engines to another address", $"canonical: {other}", "Correct the canonical link, unless this page is a copy of that one.");
            if (h.Words < FewWords) Add("thin", h.Words < 30 ? Weight.Medium : Weight.Low, p.Path, "There is little text on the page", $"{h.Words} words, without running its scripts",
                "Answer the questions a visitor has. If you see more text in the browser, the page builds it with scripts, and some robots miss that.");
            if (p.Milliseconds > SlowMs) Add("slow", Weight.Low, p.Path, "The page answered slowly", string.Create(CultureInfo.InvariantCulture, $"{p.Milliseconds / 1000.0:0.0} seconds, measured once"), "Check again later. If it stays slow, ask your host.");
            if (p != home) continue;
            if (!h.StructuredData) Add("structured", Weight.Low, p.Path, "No structured data about the business", "No JSON-LD on the home page", "Add an Organization or LocalBusiness block with the name, address and opening times.");
            if (!h.OgTitle) Add("og", Weight.Low, p.Path, "Shared links have no title of their own", "No og:title on the home page", "Add og:title, og:description and og:image, so that a shared link looks right.");
        }

        var open = site.Pages.Where(p => p.Html is not null && p.Status == 200 && !found.Any(f => f.Key == $"noindex|{p.Path}")).ToList();
        Same("title-same", "Several pages have the same title", h => h.Title);
        Same("description-same", "Several pages have the same description", h => h.Description);
        return [.. found.OrderBy(f => f.Weight).ThenBy(f => f.Page, StringComparer.Ordinal).ThenBy(f => f.Key, StringComparer.Ordinal)];

        void Same(string code, string title, Func<HtmlPage, string?> what)
        {
            foreach (var g in open.Where(p => !string.IsNullOrEmpty(what(p.Html!))).GroupBy(p => what(p.Html!)!).Where(g => g.Count() > 1))
                foreach (var p in g)
                    Add(code, Weight.Medium, p.Path, title, $"“{g.Key}”, also on {string.Join(", ", g.Where(x => x != p).Select(x => x.Path))}", "Give every page its own.");
        }
    }

    /// Findings of the check before that are gone. A page that wasn't read this time proves nothing, so its findings are left out.
    public static List<Finding> Fixed(IReadOnlyList<Finding> before, IReadOnlyList<Finding> now, IReadOnlyCollection<string> readNow)
    {
        var still = now.Select(f => f.Key).ToHashSet();
        return [.. before.Where(f => !still.Contains(f.Key) && (f.Page == "/" || readNow.Contains(f.Page)))];
    }

    /// The pages whose title or description is worth writing again.
    public static bool NeedsWords(Finding f) => f.Key.StartsWith("title-") || f.Key.StartsWith("description-");

    private static string? CanonicalElsewhere(string? canonical, string page)
    {
        if (string.IsNullOrEmpty(canonical) || !Uri.TryCreate(new Uri(page), canonical, out var to)) return null;
        static string Plain(Uri u) => $"{u.Scheme}://{u.Host}{u.AbsolutePath.TrimEnd('/')}";
        return Plain(to).Equals(Plain(new Uri(page)), StringComparison.OrdinalIgnoreCase) ? null : to.ToString();
    }

    private static string Short(string src) => src.Length == 0 ? "(no address)" : src.StartsWith("data:") ? "(inline image)" : ContentRules.Cut(src, 80);
}

/// Reads one site from its home page: robots.txt, the sitemap, then the pages the home page and the sitemap name, one after another.
public sealed class SiteCrawler(IPageReader reader, IConfiguration config)
{
    private static readonly HashSet<string> NoPages = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".svg", ".ico", ".css", ".js", ".json", ".xml", ".txt", ".zip", ".mp3", ".mp4", ".webm", ".woff", ".woff2", ".docx", ".xlsx" };

    public async Task<SiteReading> ReadAsync(Uri address, CancellationToken ct)
    {
        var (robots, trouble) = await RobotsAsync(address, ct);
        if (trouble is not null) return new(address, null, false, [], trouble);
        if (robots?.Allows(PageReader.Agent, address.PathAndQuery) == false) return new(address, robots, false, [], "Its robots.txt asks robots like ours not to read this page.");
        var first = await reader.GetAsync(address, ct);
        if (first.Status == 0) return new(address, robots, false, [], first.Problem);
        var home = first.Url;   // after redirects, such as to www
        if (!home.Host.Equals(address.Host, StringComparison.OrdinalIgnoreCase))
        {
            (robots, trouble) = await RobotsAsync(home, ct);
            if (trouble is not null) return new(home, null, false, [], trouble);
            if (robots?.Allows(PageReader.Agent, home.PathAndQuery) == false) return new(home, robots, false, [], "Its robots.txt asks robots like ours not to read this page.");
        }

        List<SeoPage> pages = [Page(home.PathAndQuery, first, null)];
        var seen = new HashSet<string>(StringComparer.Ordinal) { Same(home.PathAndQuery), Same(address.PathAndQuery) };
        var queue = new Queue<(Uri Url, string From)>();
        Follow(pages[0]);
        var (hasSitemap, listed) = await SitemapAsync(home, robots, ct);
        foreach (var url in listed) Enqueue(url, "the sitemap");
        while (queue.Count > 0 && pages.Count < SeoRules.MaxPages)
        {
            var (url, from) = queue.Dequeue();
            if (robots?.Allows(PageReader.Agent, url.PathAndQuery) == false) continue;
            await PauseAsync(url, ct);
            var answer = await reader.GetAsync(url, ct);
            if (answer.Status != 0 && !SameHost(answer.Url, home)) continue;   // the link leads away from the site
            if (answer.Status != 0 && Same(answer.Url.PathAndQuery) != Same(url.PathAndQuery) && !seen.Add(Same(answer.Url.PathAndQuery))) continue;   // a redirect to a page we have
            var page = Page(answer.Status == 0 ? url.PathAndQuery : answer.Url.PathAndQuery, answer, from);
            pages.Add(page);
            Follow(page);
        }
        return new(home, robots, hasSitemap, pages, null);

        void Follow(SeoPage page)
        {
            if (page.Html is null) return;
            var start = new Uri(page.Url);
            if (page.Html.BaseHref is { } b && Uri.TryCreate(start, b, out var other)) start = other;
            foreach (var link in page.Html.Links)
                if (Uri.TryCreate(start, link, out var to)) Enqueue(to, page.Path);
        }
        void Enqueue(Uri to, string from)
        {
            // addresses with a question mark are left alone: calendars and filters make endless ones
            if (to.Scheme is not ("http" or "https") || !SameHost(to, home) || to.Query.Length > 0 || queue.Count >= 200) return;
            if (NoPages.Contains(Path.GetExtension(to.AbsolutePath)) || to.AbsolutePath.StartsWith("/cdn-cgi/")) return;
            if (seen.Add(Same(to.AbsolutePath))) queue.Enqueue((new Uri(home, to.AbsolutePath), from));
        }
    }

    private static string Same(string path) => path.Length > 1 ? path.TrimEnd('/') : path;
    private static bool SameHost(Uri a, Uri b) => a.Host.Equals(b.Host, StringComparison.OrdinalIgnoreCase);

    private static SeoPage Page(string path, PageAnswer a, string? from) => new(ContentRules.Cut(path, 300), a.Status, a.Url.ToString(), a.Milliseconds, from, a.Problem, a.RobotsHeader,
        a.Ok && a.Body.Length > 0 ? HtmlPage.Parse(a.Body) : null);

    /// No robots.txt allows everything; a server that fails on it forbids everything (RFC 9309). Some sites answer every address with their
    /// home page: that is no robots.txt.
    public async Task<(RobotsTxt? Robots, string? Trouble)> RobotsAsync(Uri site, CancellationToken ct)
    {
        var a = await reader.GetAsync(new Uri(site, "/robots.txt"), ct);
        if (a.Status == 0) return (null, a.Problem);
        if (a.Status >= 500) return (null, $"Its robots.txt answers {a.Status}, so robots have to stay away for now.");
        return (a.Ok && !IsHtml(a.Body) ? RobotsTxt.Parse(a.Body) : null, null);
    }

    private async Task<(bool Has, List<Uri> Pages)> SitemapAsync(Uri home, RobotsTxt? robots, CancellationToken ct)
    {
        var address = robots?.Sitemaps.FirstOrDefault() is { } named && Uri.TryCreate(home, named, out var to) ? to : new Uri(home, "/sitemap.xml");
        await PauseAsync(address, ct);
        var a = await reader.GetAsync(address, ct);
        if (!a.Ok || !a.Body.Contains("<urlset", StringComparison.OrdinalIgnoreCase) && !a.Body.Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase)) return (false, []);
        List<Uri> pages = [];
        for (var i = 0; pages.Count < 50 && (i = a.Body.IndexOf("<loc>", i, StringComparison.OrdinalIgnoreCase)) >= 0;)
        {
            var end = a.Body.IndexOf('<', i + 5);
            if (end < 0) break;
            if (Uri.TryCreate(System.Net.WebUtility.HtmlDecode(a.Body[(i + 5)..end].Trim()), UriKind.Absolute, out var page)) pages.Add(page);
            i = end;
        }
        return (true, pages);
    }

    public Task PauseAsync(Uri next, CancellationToken ct) => DemoSites.Has(next.Host) ? Task.CompletedTask : Task.Delay(Math.Clamp(config.GetValue("Research:PauseMs", 700), 0, 10_000), ct);

    private static bool IsHtml(string body) => body.AsSpan().TrimStart() is var s && (s.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) || s.StartsWith("<html", StringComparison.OrdinalIgnoreCase));
}
