using System.Net;
using System.Text;
using GrowthDesk.Crm.Api.Research;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GrowthDesk.Crm.Tests;

/// Day 35 without a database, a network or an AI.
public sealed class ResearchRulesTests
{
    // ---- reading a page ----

    [Fact]
    public void A_page_gives_its_head_its_headings_and_its_lines()
    {
        var p = HtmlPage.Parse("""
            <!DOCTYPE html><!-- <h1>not this</h1> --><HTML lang='en'><head><meta charset=utf-8><title>
              Fish &amp; Chips </title><META NAME="Description" content="Fresh &quot;today&quot;"><meta name=viewport content="width=device-width">
            <link rel="shortcut icon" href="/i.ico"><link href=/canonical rel=canonical><script>var a = "<h1>no</h1>"; if (1 < 2) {}</script>
            <script type="application/ld+json">{"a":"<b>"}</script><style>p{color:red}</style></head>
            <body><svg><title>An icon</title></svg><h1>Our <em>fish</em></h1><p>Fresh<b> every</b> day,<br>5 &lt; 6 &pound;4.50</p>
            <img src=a.jpg><img src="b.jpg" alt=""><img src="c.jpg" alt="A boat"><img src=d.jpg role=presentation><a href="/menu">Menu</a> a < b</body></HTML>
            """);
        Assert.Equal(("Fish & Chips", "Fresh \"today\"", "en", "/canonical", true, true), (p.Title, p.Description, p.Lang, p.Canonical, p.Viewport, p.StructuredData));
        Assert.Equal(["Our fish"], p.H1);
        Assert.Equal(["Our fish", "Fresh every day,", "5 < 6 £4.50", "Menu a < b"], p.Lines);
        Assert.Equal((4, "a.jpg"), (p.Images, Assert.Single(p.ImagesWithoutAlt)));
        Assert.Equal(["/menu"], p.Links);
        Assert.Null(p.Robots);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<")]
    [InlineData("</")]
    [InlineData("<!--")]
    [InlineData("<title>open")]
    [InlineData("<a href=\"x")]
    [InlineData("<a href=")]
    [InlineData("<h1>open <script>x")]
    [InlineData("<p a=1 a=2 / / >x</p")]
    [InlineData("&#0;&#xD800;<p>\0x")]
    public void Broken_html_is_read_as_far_as_it_goes(string html) => Assert.DoesNotContain(HtmlPage.Parse(html).Lines, l => l.Contains('\0'));

    [Theory]
    [InlineData("<a ")]
    [InlineData("<!--")]
    [InlineData("<script>")]
    [InlineData("<svg>")]
    [InlineData("<p title='")]
    [InlineData("</")]
    [InlineData("< ")]
    public void A_hostile_page_doesnt_take_long(string bit)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        HtmlPage.Parse(string.Concat(Enumerable.Repeat(bit, PageReader.MaxBytes / bit.Length)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    // ---- which addresses ----

    [Theory]
    [InlineData("narasimhasn.com", "https://narasimhasn.com/")]
    [InlineData(" http://Example.org/A?b=1#c ", "http://example.org/A?b=1")]
    [InlineData("https://biscuit-and-bark.example", "https://biscuit-and-bark.example/")]
    public void A_public_address_is_taken(string typed, string url) => Assert.Equal((url, null), (PublicAddress.Read(typed).Url?.ToString(), PublicAddress.Read(typed).Problem));

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("ftp://example.org")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://localhost")]
    [InlineData("http://localhost:8090")]
    [InlineData("http://crm-api:8080/health")]
    [InlineData("http://postgres")]
    [InlineData("https://example.org:8443")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://2130706433")]
    [InlineData("http://0x7f.1")]
    [InlineData("http://[::1]/")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://metadata.google.internal")]
    [InlineData("http://router.local")]
    [InlineData("https://user:secret@example.org")]
    [InlineData("https://some-shop.example")]
    public void Anything_else_is_refused(string typed)
    {
        var (url, problem) = PublicAddress.Read(typed);
        Assert.Null(url);
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("127.0.0.53", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.17.0.2", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fe80::1", false)]
    public void Only_public_ip_addresses_are_connected_to(string ip, bool ok) => Assert.Equal(ok, PublicAddress.IsPublic(IPAddress.Parse(ip)));

    [Fact]
    public async Task A_name_that_leads_to_this_machine_is_not_connected_to()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new HttpClient(PageReader.Handler());
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/"));
        Assert.Equal("Only public websites can be read.", PageReader.Reason(ex));
        Assert.False(listener.Pending());
    }

    // ---- the reader ----

    [Fact]
    public async Task A_redirect_is_followed_and_every_stop_is_looked_at()
    {
        var web = new FakeWeb { ["http://a.org/"] = Go("https://www.a.org/home"), ["https://www.a.org/home"] = Page("<p>Hello</p>"), ["https://b.org/"] = Go("http://169.254.169.254/latest"), ["https://c.org/"] = Go("/") };
        var ok = await web.Reader.GetAsync(new("http://a.org/"), default);
        Assert.Equal(("https://www.a.org/home", 200, "<p>Hello</p>"), (ok.Url.ToString(), ok.Status, ok.Body));
        var inside = await web.Reader.GetAsync(new("https://b.org/"), default);
        Assert.Equal((0, "Only public websites can be read."), (inside.Status, inside.Problem));
        Assert.DoesNotContain(web.Asked, u => u.Contains("169.254"));
        Assert.Equal("It redirects more than 5 times.", (await web.Reader.GetAsync(new("https://c.org/"), default)).Problem);
        Assert.All(web.Agents, a => Assert.Contains("GrowthDeskBot", a));
    }

    [Fact]
    public async Task Too_much_is_cut_and_other_files_are_left_alone()
    {
        var web = new FakeWeb
        {
            ["https://a.org/"] = () => new(HttpStatusCode.OK) { Content = new StringContent(new string('x', PageReader.MaxBytes * 2), Encoding.UTF8, "text/html") },
            ["https://a.org/file"] = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("application/pdf") } } },
        };
        Assert.Equal(PageReader.MaxBytes, (await web.Reader.GetAsync(new("https://a.org/"), default)).Body.Length);
        Assert.Equal("It is not a web page.", (await web.Reader.GetAsync(new("https://a.org/file"), default)).Problem);
    }

    [Fact]
    public void The_alphabet_comes_from_the_header_then_from_the_page()
    {
        var western = Encoding.Latin1.GetBytes("<meta charset=\"windows-1252\"><p>£5 café");
        _ = PageReader.Handler();
        Assert.Contains("£5 café", PageReader.Decode(western, null));
        Assert.Contains("£5 café", PageReader.Decode(Encoding.UTF8.GetBytes("<p>£5 café"), "\"utf-8\""));
        Assert.Contains("£5", PageReader.Decode(Encoding.UTF8.GetBytes("<p>£5"), "no-such-thing"));
    }

    // ---- robots.txt ----

    [Theory]
    [InlineData("GrowthDeskBot", "/", true)]
    [InlineData("GrowthDeskBot", "/private/a", false)]
    [InlineData("GrowthDeskBot", "/private/open/a", true)]
    [InlineData("GrowthDeskBot", "/file.pdf", false)]
    [InlineData("GrowthDeskBot", "/file.pdf.html", true)]
    [InlineData("Googlebot", "/private/a", true)]
    [InlineData("Googlebot", "/shop/1/print", false)]
    [InlineData("OtherBot", "/shop/1/print", false)]
    public void The_longest_rule_of_the_right_group_counts(string agent, string path, bool ok) => Assert.Equal(ok, RobotsTxt.Parse("""
        # a comment
        User-agent: *
        Disallow: /private/   # not here
        Allow: /private/open/
        Disallow: /*.pdf$

        User-agent: Googlebot
        User-agent: OtherBot
        Crawl-delay: 5
        Disallow: /shop/*/print
        Disallow:
        Sitemap: https://a.org/map.xml
        """).Allows(agent, path));

    [Fact]
    public void A_rule_full_of_stars_is_no_trouble()
    {
        var robots = RobotsTxt.Parse($"User-agent: *\nDisallow: /{string.Concat(Enumerable.Repeat("*a", 500))}$");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(robots.Allows("x", "/" + new string('a', 5000) + "b"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2));
    }

    // ---- the website check ----

    [Fact]
    public async Task Harbourlines_invented_website_has_the_mistakes_that_were_put_in()
    {
        var site = await new FakeWeb().Crawler.ReadAsync(new($"https://{DemoSites.Harbourline}/"), default);
        Assert.Null(site.Problem);
        Assert.Equal(["/", "/selling", "/renting", "/mortgages", "/news", "/contact"], site.Pages.Select(p => p.Path));
        var found = SeoRules.Check(site);
        Assert.Equal(new[]
        {
            "noindex|/renting", "broken|/news", "title-same|/contact", "thin|/contact", "description-missing|/selling",
            "title-same|/mortgages", "h1-missing|/mortgages", "thin|/mortgages", "viewport|/mortgages",
        }.Order(), found.Where(f => f.Weight != Weight.Low).Select(f => f.Key).Order());
        Assert.Equal("Answer 404, linked from /", found.Single(f => f.Key == "broken|/news").Evidence);
        Assert.Equal("2 of 2: /img/harbour.jpg, /img/team.jpg", found.Single(f => f.Key == "alt|/").Evidence);
        Assert.Equal("“Home” (4 characters)", found.Single(f => f.Key == "title-short|/").Evidence);
        Assert.Contains("(93 characters)", found.Single(f => f.Key == "title-long|/selling").Evidence);
        Assert.Contains("also on /contact", found.Single(f => f.Key == "title-same|/mortgages").Evidence);   // not on /renting, which nobody can find anyway
        Assert.DoesNotContain(found, f => f.Page == "/renting" && !f.Key.StartsWith("noindex"));
        Assert.All(found, f => Assert.False(string.IsNullOrWhiteSpace(f.Evidence) || string.IsNullOrWhiteSpace(f.Fix)));
    }

    [Fact]
    public async Task A_good_page_has_nothing_to_report()
    {
        var web = new FakeWeb { ["https://a.org/robots.txt"] = Text("Sitemap: https://a.org/map.xml"), ["https://a.org/map.xml"] = Text("<urlset><url><loc>https://a.org/</loc></url></urlset>"), ["https://a.org/"] = Page(Good) };
        Assert.Empty(SeoRules.Check(await web.Crawler.ReadAsync(new("https://a.org/"), default)));
    }

    [Fact]
    public async Task The_crawler_stays_on_the_site_keeps_to_robots_and_stops_at_ten()
    {
        var web = new FakeWeb
        {
            ["https://a.org/robots.txt"] = Text("User-agent: *\nDisallow: /secret"),
            ["https://a.org/"] = Page("<a href='/secret/1'>s</a><a href='https://other.org/'>o</a><a href='/out'>x</a><a href='mailto:a@b.c'>m</a><a href='/a.pdf'>p</a><a href='/list?page=2'>q</a><a href='#top'>t</a><a href='/1#x'>1</a><a href='/1/'>1</a>"
                + string.Concat(Enumerable.Range(2, 20).Select(i => $"<a href='{i}'>{i}</a>"))),
            ["https://a.org/out"] = Go("https://other.org/"),
        };
        for (var i = 1; i <= 21; i++) web[$"https://a.org/{i}"] = Page("<p>x</p>");
        var site = await web.Crawler.ReadAsync(new("https://a.org/"), default);
        Assert.Equal(["/", "/1", "/2", "/3", "/4", "/5", "/6", "/7", "/8", "/9"], site.Pages.Select(p => p.Path));
        Assert.DoesNotContain(web.Asked, u => u.Contains("secret") || u.Contains("pdf") || u.Contains('?') || u.Contains("mailto"));
    }

    [Fact]
    public async Task A_site_that_doesnt_want_us_or_fails_is_left_alone()
    {
        var no = new FakeWeb { ["https://a.org/robots.txt"] = Text("User-agent: *\nDisallow: /"), ["https://b.org/robots.txt"] = () => new(HttpStatusCode.ServiceUnavailable) };
        Assert.Contains("robots.txt asks", (await no.Crawler.ReadAsync(new("https://a.org/"), default)).Problem);
        Assert.Contains("answers 503", (await no.Crawler.ReadAsync(new("https://b.org/"), default)).Problem);
        Assert.Equal(["https://a.org/robots.txt", "https://b.org/robots.txt"], no.Asked);
    }

    [Fact]
    public async Task A_home_page_in_place_of_robots_and_sitemap_is_neither()
    {
        var web = new FakeWeb { ["https://a.org/robots.txt"] = Page(Good), ["https://a.org/sitemap.xml"] = Page(Good), ["https://a.org/"] = Page(Good) };
        Assert.Equal(["sitemap|/"], SeoRules.Check(await web.Crawler.ReadAsync(new("https://a.org/"), default)).Select(f => f.Key));
    }

    [Fact]
    public void What_is_gone_is_fixed_only_when_the_page_was_read_again()
    {
        Finding F(string key) => new(key, Weight.Low, key.Split('|')[1], "", "", "");
        Assert.Equal(["a|/1"], SeoRules.Fixed([F("a|/1"), F("b|/1"), F("a|/2")], [F("b|/1")], ["/", "/1"]).Select(f => f.Key));
    }

    // ---- competitors ----

    [Fact]
    public void Only_lines_that_came_or_went_are_changes()
    {
        var (added, removed) = RivalRules.Compare(["Monthly box: £12.", "It’s fresh", "Free delivery"], ["Free   delivery", "It's fresh", "Monthly box: £11."]);
        Assert.Equal(["Monthly box: £11."], added);
        Assert.Equal(["Monthly box: £12."], removed);
    }

    [Fact]
    public void A_quote_counts_only_where_it_stands()
    {
        RivalPage page = new(Guid.Empty, "B", "https://b.example/", new(2040, 1, 2), ["New: “puppy box” for £14"], ["Old offer"], [], null);
        Assert.Equal(("New", "New: “puppy box” for £14"), RivalRules.Proof([page], "\"puppy box\" for £14") is { } p ? (p.Kind, p.Line) : default);
        Assert.Equal("Gone", RivalRules.Proof([page], "old offer")?.Kind);
        Assert.Null(RivalRules.Proof([page], "puppy box for £15"));
        Assert.Null(RivalRules.Proof([page], "\"\""));
    }

    [Fact]
    public void Every_competitor_of_the_demo_has_something_new_each_week()
    {
        foreach (var url in new[] { "biscuit-and-bark.example/", "biscuit-and-bark.example/subscriptions", "muddy-paws-pantry.example/", "copperfield-homes.example/", "copperfield-homes.example/landlords", "quayside-property.example/", "blue-kite-football.example/" })
            for (var week = new DateOnly(2026, 12, 21); week < new DateOnly(2027, 6, 1); week = week.AddDays(7))
            {
                List<string> Lines(DateOnly day) => RivalRules.Lines(HtmlPage.Parse(DemoSites.Get(new("https://" + url), day).Body));
                var (added, removed) = RivalRules.Compare(Lines(week), Lines(week.AddDays(7)));
                Assert.NotEmpty(added.Concat(removed));
                Assert.Equal(Lines(week), Lines(week.AddDays(6)));
            }
    }

    [Theory]
    [InlineData("2040-01-02T06:59", false)]   // a Monday
    [InlineData("2040-01-02T07:00", true)]
    [InlineData("2040-01-04T03:00", true)]    // the service slept on Monday
    public void Monday_starts_at_seven(string local, bool due) => Assert.Equal(due, RivalRules.IsDue(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture)));

    // ---- the AI's words ----

    [Theory]
    [InlineData("Fresh fish in Whitby", null)]
    [InlineData("Fish", "The title has 4 characters")]
    [InlineData("Fresh fish, 20% off in Whitby", "20 isn't in the page")]
    [InlineData("Guaranteed fresh fish in Whitby", "is a promise")]
    public void A_title_says_only_what_the_page_says(string title, string? problem)
    {
        var got = ResearchWriter.WordsProblem(title, "We sell fresh fish by the harbour in Whitby, every day but Sunday.", "Fresh fish by the harbour in Whitby");
        if (problem is null) Assert.Null(got); else Assert.Contains(problem, got);
    }

    private const string Good = """
        <!doctype html><html lang="en"><head><title>Fresh fish by the harbour in Whitby</title><meta name="viewport" content="x"><meta property="og:title" content="Fish">
        <meta name="description" content="We sell fresh fish by the harbour in Whitby, every day but Sunday. Come before noon."><script type="application/ld+json">{}</script></head>
        <body><h1>Fresh fish</h1><img src="a" alt="A boat"><p>word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word
        word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word
        word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word word</p></body></html>
        """;

    private static Func<HttpResponseMessage> Page(string html) => () => new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
    private static Func<HttpResponseMessage> Text(string text) => () => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };
    private static Func<HttpResponseMessage> Go(string to) => () => new(HttpStatusCode.MovedPermanently) { Headers = { Location = new(to, UriKind.RelativeOrAbsolute) } };

    /// Websites by address; anything else is a 404. Nothing goes over the network.
    private sealed class FakeWeb : Dictionary<string, Func<HttpResponseMessage>>, IHttpClientFactory
    {
        public List<string> Asked { get; } = [];
        public List<string> Agents { get; } = [];
        public PageReader Reader => new(this, TimeProvider.System, NullLogger<PageReader>.Instance);
        public SiteCrawler Crawler => new(Reader, new ConfigurationBuilder().AddInMemoryCollection([new("Research:PauseMs", "0")]).Build());
        public HttpClient CreateClient(string name) => new(new Answers(this));

        private sealed class Answers(FakeWeb web) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                web.Asked.Add(request.RequestUri!.ToString());
                web.Agents.Add(request.Headers.UserAgent.ToString());
                return Task.FromResult(web.TryGetValue(request.RequestUri.ToString(), out var answer) ? answer() : new(HttpStatusCode.NotFound) { Content = new StringContent("", Encoding.UTF8, "text/html") });
            }
        }
    }
}
