using System.Net;
using GrowthDesk.Crm.Api.Journeys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GrowthDesk.Crm.Tests;

/// Day 23: the journey alert carries the key in X-GrowthDesk-Key everywhere, and also in x-make-apikey for a Make hook,
/// so Make's own webhook API key check can turn away anyone else.
public sealed class JourneyNotifierTests
{
    private static readonly string Key = new('k', 24);   // a dummy, made at run time so the secret scan has nothing to flag

    private static JourneyNotice Notice() => new("harbourline", "Harbourline Estates", "Test from GrowthDesk", 0,
        "Test: GrowthDesk can reach this workflow.", "Test", null, null, null, null, "https://example.com/automations");

    private static (N8nJourneyNotifier Notifier, Capture Capture) Make(string url, HttpStatusCode status = HttpStatusCode.OK)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Journeys:N8nWebhookUrl"] = url,
            ["Journeys:N8nWebhookKey"] = Key,
        }).Build();
        var capture = new Capture(status);
        return (new N8nJourneyNotifier(new Factory(capture), config, NullLogger<N8nJourneyNotifier>.Instance), capture);
    }

    [Fact]
    public async Task A_make_hook_gets_the_key_in_its_own_api_key_header_too()
    {
        var (notifier, capture) = Make("https://hook.eu1.make.com/abc123w8vu");
        var (outcome, detail) = await notifier.NotifyAsync(Notice(), CancellationToken.None);

        Assert.Equal("Notified", outcome);
        Assert.StartsWith("Make told", detail);
        Assert.Equal(Key, Header(capture, N8nJourneyNotifier.Header));
        Assert.Equal(Key, Header(capture, N8nJourneyNotifier.MakeHeader));
    }

    [Theory]
    [InlineData("https://hooks.zapier.com/hooks/catch/1/abc/")]
    [InlineData("http://n8n:5678/webhook/growthdesk-journey")]
    public async Task Other_platforms_get_only_the_growthdesk_header(string url)
    {
        var (notifier, capture) = Make(url);
        await notifier.NotifyAsync(Notice(), CancellationToken.None);

        Assert.Equal(Key, Header(capture, N8nJourneyNotifier.Header));
        Assert.Null(Header(capture, N8nJourneyNotifier.MakeHeader));
    }

    [Fact]
    public async Task A_make_hook_that_refuses_the_key_says_so()
    {
        var (notifier, _) = Make("https://hook.eu1.make.com/abc123w8vu", HttpStatusCode.Unauthorized);
        var (outcome, detail) = await notifier.NotifyAsync(Notice(), CancellationToken.None);

        Assert.Equal("Failed", outcome);
        Assert.Contains("API key in Make", detail);
    }

    private static string? Header(Capture c, string name) =>
        c.Request!.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : null;

    private sealed class Capture(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
