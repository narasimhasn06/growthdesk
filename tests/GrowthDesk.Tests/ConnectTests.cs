using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GrowthDesk.Gateway.Connect;
using GrowthDesk.Gateway.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GrowthDesk.Tests;

/// Day 30: Claude's sign-in, played from both sides: the person at the consent page and Claude at the token endpoint.
[Collection(GatewayFactory.OneAtATime)]
public sealed class ConnectTests(GatewayFactory factory) : IClassFixture<GatewayFactory>
{
    private const string Site = "http://localhost:5174";
    private const string Claude = "https://claude.ai/oauth/mcp-client-metadata";
    private const string Back = "https://claude.ai/api/mcp/auth_callback";
    private static readonly string Verifier = new('v', 50);
    private static readonly string Challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    private static ConnectRequest Ask(string client = Claude, string back = Back) => new(client, back, "code", Challenge, "S256", "st-1", Site + "/api/mcp");

    // ---- discovery ----

    [Fact]
    public async Task Without_a_token_Claude_learns_where_to_sign_in()
    {
        var http = factory.CreateClient();
        var res = await http.PostAsJsonAsync("/api/mcp", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        var challenge = res.Headers.WwwAuthenticate.ToString();
        Assert.Contains($"resource_metadata=\"{Site}/.well-known/oauth-protected-resource/api/mcp\"", challenge);

        var resource = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/api/mcp");
        Assert.Equal(Site + "/api/mcp", resource.GetProperty("resource").GetString());
        Assert.Equal(Site, resource.GetProperty("authorization_servers")[0].GetString());
        var server = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server");
        Assert.Equal(Site, server.GetProperty("issuer").GetString());
        Assert.True(server.GetProperty("client_id_metadata_document_supported").GetBoolean());   // Claude wants these two
        Assert.Equal("none", server.GetProperty("token_endpoint_auth_methods_supported")[0].GetString());
        Assert.Equal("S256", server.GetProperty("code_challenge_methods_supported")[0].GetString());
    }

    // ---- the rules ----

    [Theory]
    [InlineData("https://claude.ai/oauth/mcp-client-metadata", "Claude")]
    [InlineData("https://claude.ai/oauth/claude-code-client-metadata", "Claude Code")]
    [InlineData("https://claude.ai.evil.example/oauth/x", null)]
    [InlineData("https://claude.ai@evil.example/oauth/x", null)]
    [InlineData("https://claude.ai:8443/oauth/x", null)]
    [InlineData("http://claude.ai/oauth/x", null)]
    [InlineData("https://claude.ai/", null)]
    [InlineData("claude", null)]
    [InlineData(null, null)]
    public void Only_Claude_is_let_in(string? clientId, string? name) => Assert.Equal(name, ConnectRules.ClientName(clientId));

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("http://localhost:3118/callback", true)]
    [InlineData("http://127.0.0.1:50000/callback", true)]
    [InlineData("https://claude.ai/api/mcp/auth_callback?next=x", false)]
    [InlineData("https://claude.ai/share/abc", false)]
    [InlineData("https://evil.example/api/mcp/auth_callback", false)]
    [InlineData("http://localhost.evil.example/callback", false)]
    [InlineData("http://localhost:3118/other", false)]
    [InlineData("https://localhost/callback", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public void The_answer_goes_to_Claudes_own_addresses_only(string? uri, bool allowed) => Assert.Equal(allowed, ConnectRules.RedirectAllowed(uri));

    // ---- the consent page ----

    [Fact]
    public async Task The_consent_page_is_for_signed_in_users_and_names_who_asks()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync("/api/oauth/request", Ask())).StatusCode);
        var (http, _) = await UserAsync("Agent");
        var ask = await Read(await http.PostAsJsonAsync("/api/oauth/request", Ask("https://claude.ai/oauth/claude-code-client-metadata", "http://localhost:3118/callback")));
        Assert.Equal("Claude Code", ask.GetProperty("clientName").GetString());
        Assert.True(ask.GetProperty("local").GetBoolean());

        ConnectRequest[] bad = [Ask("https://evil.example/x"), Ask(back: "https://evil.example/"), Ask() with { CodeChallengeMethod = "plain" },
            Ask() with { CodeChallenge = "short" }, Ask() with { ResponseType = "token" }, Ask() with { Resource = "https://other.example/api/mcp" }];
        foreach (var b in bad)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/oauth/request", b)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/oauth/answer", new ConnectAnswer(b, "harbourline", true, true))).StatusCode);
        }
    }

    [Fact]
    public async Task No_sends_Claude_back_without_a_code()
    {
        var (http, id) = await UserAsync("Agent");
        var to = await Read(await http.PostAsJsonAsync("/api/oauth/answer", new ConnectAnswer(Ask(), null, false, false)));
        Assert.Equal($"{Back}?state=st-1&error=access_denied", to.GetProperty("redirectTo").GetString());
        Assert.Equal(0, await Db(db => db.McpConnections.CountAsync(c => c.UserId == id)));
    }

    // ---- the whole way ----

    [Fact]
    public async Task Claude_signs_in_calls_as_the_user_refreshes_and_is_cut_off()
    {
        var (http, id) = await UserAsync("Agent");
        var claude = factory.CreateClient();
        var tokens = await ConnectAsync(http, claude, canWrite: true);
        Assert.Equal("crm.read crm.write", tokens.GetProperty("scope").GetString());

        // the agents service (the stub answers with what it was sent) gets a short token of the user, never Claude's
        var seen = await Read(await Mcp(claude, tokens));
        Assert.Equal("/api/agents/mcp", seen.GetProperty("path").GetString());
        var sent = seen.GetProperty("headers");
        Assert.Equal("2025-11-25", sent.GetProperty("mcp-protocol-version").GetString());
        Assert.Equal(GatewayFactory.ServiceKey, sent.GetProperty("x-internal-key").GetString());
        var inner = new JsonWebToken(sent.GetProperty("authorization").GetString()![7..]);
        Assert.Equal(id, inner.Subject);
        Assert.Equal("Test User (Claude)", inner.GetClaim("name").Value);
        Assert.Equal("harbourline", inner.GetClaim("mcp_ws").Value);
        Assert.Equal("write", inner.GetClaim("mcp_access").Value);
        Assert.True(inner.ValidTo < DateTime.UtcNow.AddMinutes(3));

        // Claude's token is for /api/mcp alone
        var elsewhere = new HttpRequestMessage(HttpMethod.Get, "/api/crm/ping");
        elsewhere.Headers.Authorization = new("Bearer", tokens.GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await claude.SendAsync(elsewhere)).StatusCode);

        var next = await Read(await RefreshAsync(claude, tokens));
        Assert.NotEqual(tokens.GetProperty("refresh_token").GetString(), next.GetProperty("refresh_token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Mcp(claude, next)).StatusCode);

        var mine = await http.GetFromJsonAsync<JsonElement>("/api/oauth/connections");
        var connection = Assert.Single(mine.EnumerateArray());
        Assert.Equal("Claude", connection.GetProperty("clientName").GetString());
        Assert.NotEqual(JsonValueKind.Null, connection.GetProperty("lastUsedAt").ValueKind);

        var (other, _) = await UserAsync("Agent");
        var path = $"/api/oauth/connections/{connection.GetProperty("id").GetString()}";
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Mcp(claude, next)).StatusCode);
        await RefusedAsync(await RefreshAsync(claude, next));
    }

    [Fact]
    public async Task A_code_works_once_and_a_second_use_ends_the_connection()
    {
        var (http, _) = await UserAsync("Agent");
        var claude = factory.CreateClient();
        var code = await CodeAsync(http, true);
        await RefusedAsync(await SwapAsync(claude, code, verifier: new string('x', 50)));
        await RefusedAsync(await SwapAsync(claude, code, back: "http://localhost:1/callback"));
        await RefusedAsync(await SwapAsync(claude, code, client: "https://claude.ai/oauth/other"));
        var tokens = await Read(await SwapAsync(claude, code));
        Assert.Equal(HttpStatusCode.OK, (await Mcp(claude, tokens)).StatusCode);
        await RefusedAsync(await SwapAsync(claude, code));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Mcp(claude, tokens)).StatusCode);
    }

    [Fact]
    public async Task A_lost_refresh_may_be_repeated_but_an_old_token_ends_the_connection()
    {
        var (http, id) = await UserAsync("Agent");
        var claude = factory.CreateClient();
        var first = await ConnectAsync(http, claude, true);
        await Read(await RefreshAsync(claude, first));
        var again = await Read(await RefreshAsync(claude, first));   // the answer got lost: within a minute that's fine
        await Db(async db => await db.McpTokens.Where(t => t.UsedAt != null && db.McpConnections.Any(c => c.Id == t.ConnectionId && c.UserId == id))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.UsedAt, DateTime.UtcNow.AddMinutes(-5))));
        await RefusedAsync(await RefreshAsync(claude, first));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Mcp(claude, again)).StatusCode);
    }

    [Fact]
    public async Task Tokens_run_out_and_a_locked_user_is_out_at_once()
    {
        var (http, id) = await UserAsync("Agent");
        var claude = factory.CreateClient();
        var tokens = await ConnectAsync(http, claude, true);
        await Db(async db => await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnd, DateTimeOffset.UtcNow.AddHours(1))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Mcp(claude, tokens)).StatusCode);
        await Db(async db => await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnd, (DateTimeOffset?)null)));
        Assert.Equal(HttpStatusCode.OK, (await Mcp(claude, tokens)).StatusCode);
        await Db(async db => await db.McpTokens.Where(t => t.Kind == McpTokenKind.Access && db.McpConnections.Any(c => c.Id == t.ConnectionId && c.UserId == id))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.ExpiresAt, DateTime.UtcNow.AddMinutes(-1))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Mcp(claude, tokens)).StatusCode);
    }

    [Fact]
    public async Task A_viewer_gets_a_read_only_connection_whatever_was_asked()
    {
        var (http, _) = await UserAsync("Viewer");
        var claude = factory.CreateClient();
        var tokens = await ConnectAsync(http, claude, canWrite: true);
        Assert.Equal("crm.read", tokens.GetProperty("scope").GetString());
        var seen = await Read(await Mcp(claude, tokens));
        Assert.Equal("read", new JsonWebToken(seen.GetProperty("headers").GetProperty("authorization").GetString()![7..]).GetClaim("mcp_access").Value);
    }

    [Fact]
    public async Task Only_hashes_are_stored_and_a_user_has_at_most_twenty_connections()
    {
        var (http, id) = await UserAsync("Agent");
        var claude = factory.CreateClient();
        var tokens = await ConnectAsync(http, claude, true);
        var raw = tokens.GetProperty("access_token").GetString()!;
        Assert.False(await Db(db => db.McpTokens.AnyAsync(t => t.TokenHash == raw)));
        await Db(async db =>
        {
            for (var i = 1; i < ConnectService.MaxPerUser; i++)
                db.McpConnections.Add(new McpConnection { UserId = id, Workspace = "harbourline", ClientId = Claude, ClientName = "Claude",
                    CreatedAt = DateTime.UtcNow.AddSeconds(i), ExpiresAt = DateTime.UtcNow.AddDays(1) });
            return await db.SaveChangesAsync();
        });
        await CodeAsync(http, false);
        Assert.Equal(ConnectService.MaxPerUser, (await http.GetFromJsonAsync<JsonElement>("/api/oauth/connections")).GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Mcp(claude, tokens)).StatusCode);   // the oldest made room
    }

    // ---- helpers ----

    private async Task<(HttpClient Http, string Id)> UserAsync(string role)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var email = $"connect-{Guid.NewGuid():N}@growthdesk.test";
        var user = new AppUser { UserName = email, Email = email, DisplayName = "Test User" };
        Assert.True((await users.CreateAsync(user, GatewayFactory.Password)).Succeeded);
        await users.AddToRoleAsync(user, role);
        var http = factory.CreateClient();   // signed here: /login allows five calls a minute, and an agent needs a second step
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "growthdesk", Audience = "growthdesk-api", Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = user.Id, ["email"] = email, ["role"] = role },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(GatewayFactory.SigningKey)), SecurityAlgorithms.HmacSha256)
        }));
        return (http, user.Id);
    }

    private static async Task<string> CodeAsync(HttpClient http, bool canWrite)
    {
        var to = (await Read(await http.PostAsJsonAsync("/api/oauth/answer", new ConnectAnswer(Ask(), "harbourline", canWrite, true)))).GetProperty("redirectTo").GetString()!;
        Assert.StartsWith(Back + "?", to);
        var query = QueryHelpers.ParseQuery(new Uri(to).Query);
        Assert.Equal("st-1", query["state"]);
        return query["code"]!;
    }

    private static async Task<JsonElement> ConnectAsync(HttpClient http, HttpClient claude, bool canWrite) =>
        await Read(await SwapAsync(claude, await CodeAsync(http, canWrite)));

    private static Task<HttpResponseMessage> SwapAsync(HttpClient claude, string code, string? verifier = null, string back = Back, string client = Claude) =>
        claude.PostAsync("/api/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["client_id"] = client, ["redirect_uri"] = back,
            ["code_verifier"] = verifier ?? Verifier, ["resource"] = Site + "/api/mcp"
        }));

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient claude, JsonElement tokens) =>
        claude.PostAsync("/api/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.GetProperty("refresh_token").GetString()!, ["client_id"] = Claude
        }));

    private static Task<HttpResponseMessage> Mcp(HttpClient claude, JsonElement tokens)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/mcp") { Content = JsonContent.Create(new { }) };
        req.Headers.Authorization = new("Bearer", tokens.GetProperty("access_token").GetString());
        req.Headers.Add("MCP-Protocol-Version", "2025-11-25");
        return claude.SendAsync(req);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task RefusedAsync(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("invalid_grant", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    private async Task<T> Db<T>(Func<IdentityDb, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<IdentityDb>());
    }
}
