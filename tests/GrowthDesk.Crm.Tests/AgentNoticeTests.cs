using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 28 against the real database: what the AI agents may tell the team, and who may make them.
[Collection(CrmCollection.Name)]
public sealed class AgentNoticeTests(CrmFactory factory)
{
    private const string Url = "/api/crm/w/harbourline/agents/notice";

    [Fact]
    public async Task A_report_goes_to_the_team_with_the_business_name_and_a_link()
    {
        var alerts = new RecordingAlerts();
        await using var host = Host(alerts);
        var res = await As(host, "admin@growthdesk.test", "Admin")
            .PostAsJsonAsync(Url, new { text = " 12 new leads. ", subject = "Report, last 7 days", body = "New leads: 12" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var answer = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Sent", answer.GetProperty("telegram").GetString());   // the names the Python service reads
        Assert.Equal("Off", answer.GetProperty("slack").GetString());
        Assert.Equal("Sent", answer.GetProperty("email").GetString());

        var (text, subject, body) = Assert.Single(alerts.Sent);
        Assert.StartsWith("🤖 Harbourline Estates: 12 new leads.\nhttp", text);
        Assert.EndsWith("/agents", text);
        Assert.Equal("Harbourline Estates: Report, last 7 days", subject);
        Assert.StartsWith("New leads: 12\n", body);
    }

    [Fact]
    public async Task Without_a_subject_there_is_no_email_and_a_long_text_is_cut()
    {
        var alerts = new RecordingAlerts();
        await using var host = Host(alerts);
        var res = await As(host, "admin@growthdesk.test", "Admin")
            .PostAsJsonAsync(Url, new { text = new string('x', 2000), subject = "", body = "" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var (text, subject, body) = Assert.Single(alerts.Sent);
        Assert.Null(subject);
        Assert.Null(body);
        Assert.InRange(text.Length, AgentEndpoints.MaxText, 1000);   // the Messaging service cuts at 1,000
        Assert.Contains("…\n", text);
    }

    [Fact]
    public async Task A_viewer_a_stranger_and_an_empty_text_send_nothing()
    {
        var alerts = new RecordingAlerts();
        await using var host = Host(alerts);
        var hello = new { text = "Hello" };
        Assert.Equal(HttpStatusCode.Forbidden, (await As(host, "viewer@growthdesk.test", "Viewer").PostAsJsonAsync(Url, hello)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(host, "nobody@growthdesk.test", "Agent").PostAsJsonAsync(Url, hello)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateClient().PostAsJsonAsync(Url, hello)).StatusCode);
        var ava = As(host, "admin@growthdesk.test", "Admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync(Url, new { text = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync(Url, new { text = "x", subject = new string('s', 121) })).StatusCode);
        Assert.Empty(alerts.Sent);
    }

    private WebApplicationFactory<Program> Host(ITeamAlerts alerts) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(alerts)));

    private static HttpClient As(WebApplicationFactory<Program> host, string email, string role)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CrmFactory.TokenFor(email, role));
        return client;
    }

    private sealed class RecordingAlerts : ITeamAlerts
    {
        public List<(string Text, string? Subject, string? Body)> Sent { get; } = [];

        public Task<TeamAlertResult> SendAsync(string text, CancellationToken ct) => SendAsync(text, null, null, ct);

        public Task<TeamAlertResult> SendAsync(string text, string? emailSubject, string? emailBody, CancellationToken ct)
        {
            Sent.Add((text, emailSubject, emailBody));
            return Task.FromResult(new TeamAlertResult("Sent", "Off", emailSubject is null ? "Off" : "Sent"));
        }
    }
}
