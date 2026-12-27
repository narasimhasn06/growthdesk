using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GrowthDesk.Tests;

[Collection(GatewayFactory.OneAtATime)]
public sealed class GatewayAuthTests(GatewayFactory factory) : IClassFixture<GatewayFactory>
{
    [Fact]
    public async Task Health_is_public()
    {
        var res = await factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Theory]
    [InlineData("/api/crm/ping")]
    [InlineData("/api/agents/ping")]
    [InlineData("/api/notifications/settings")]
    [InlineData("/api/support/reports")]
    [InlineData("/api/auth/me")]
    public async Task Protected_routes_need_a_token(string path)
    {
        var res = await factory.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Intake_hooks_pass_the_gateway_without_a_token()
    {
        // Day 4: outside senders have no sign-in; the CRM service checks the source key instead.
        // No CRM service runs in this test, so anything but 401 shows the gateway let the request through.
        var res = await factory.CreateClient().PostAsync("/api/hooks/harbourline",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.NotEqual(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task The_agents_service_gets_the_gateways_key_and_only_the_headers_it_needs()
    {
        // Day 24: signed here rather than through /login, which allows 5 calls a minute and is used by the tests below
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "growthdesk", Audience = "growthdesk-api", Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "u1", ["role"] = "Viewer" },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(GatewayFactory.SigningKey)), SecurityAlgorithms.HmacSha256)
        });
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/agents/ping");
        req.Headers.Add("Authorization", $"Bearer {token}");
        req.Headers.Add("X-Internal-Key", "a-key-the-caller-made-up");
        req.Headers.Add("Cookie", "cd_refresh=secret");
        req.Headers.Add("CF-Connecting-IP", "203.0.113.9");

        var res = await factory.CreateClient().SendAsync(req);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var seen = body.GetProperty("headers");
        Assert.Equal("/api/agents/ping", body.GetProperty("path").GetString());
        Assert.Equal(GatewayFactory.ServiceKey, seen.GetProperty("x-internal-key").GetString());
        Assert.Equal($"Bearer {token}", seen.GetProperty("authorization").GetString());
        Assert.Equal(Assert.Single(res.Headers.GetValues("X-Correlation-Id")), seen.GetProperty("x-correlation-id").GetString());
        foreach (var name in new[] { "cookie", "cf-connecting-ip", "x-forwarded-for" })
            Assert.False(seen.TryGetProperty(name, out _), $"{name} was sent on");
    }

    [Fact]
    public async Task Viewer_login_returns_a_token_and_no_store_header()
    {
        var res = await Login("viewer@growthdesk.test", GatewayFactory.Password);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrEmpty(body.GetProperty("accessToken").GetString()));
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Agent_login_asks_for_mfa_instead_of_tokens()
    {
        var res = await Login("agent@growthdesk.test", GatewayFactory.Password);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("mfaSetupRequired").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("mfaToken").GetString()));
        Assert.False(body.TryGetProperty("accessToken", out _));
    }

    [Fact]
    public async Task Wrong_password_is_refused()
    {
        var res = await Login("agent@growthdesk.test", "Wrong-Password-1!");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Broken_json_gets_400_not_500()
    {
        var res = await factory.CreateClient().PostAsync("/api/auth/login",
            new StringContent("{not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Errors_carry_a_correlation_id()
    {
        var res = await factory.CreateClient().GetAsync("/api/crm/ping");
        var headerId = Assert.Single(res.Headers.GetValues("X-Correlation-Id"));
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(headerId, body.GetProperty("correlationId").GetString());
    }

    private Task<HttpResponseMessage> Login(string email, string password) =>
        factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password });
}