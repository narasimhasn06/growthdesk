using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GrowthDesk.Crm.Tests;

/// Starts the CRM service against TEST_DB with the demo workspaces seeded, and signs requests the way
/// the gateway does (same issuer, audience and key), so the tests exercise the real tenancy rules.
public sealed class CrmFactory : WebApplicationFactory<Program>
{
    private const string SigningKey = "test-only-signing-key-at-least-32-bytes-long!";
    public const string InternalKey = "test-only-internal-key-0123456789";   // Day 6: the Messaging service's calls
    public const string VoiceKey = "test-only-voice-key-0123456789abcdef";   // Day 13: the ElevenLabs agent's tools
    public const string VoiceAgentId = "agent_testharbourline13";             // Day 13: Harbourline's voice agent
    public const string WebhookSecret = "wsec_test_only_post_call_secret";    // Day 14: ElevenLabs' post-call webhook
    public const string ShopifySecret = "shpss_test_only_northpaw_secret";    // Day 17: Northpaw's store signing secret
    public const string RazorpaySecret = "rzp_whsec_test_only_northpaw";      // Day 22: Northpaw's Razorpay webhook secret

    /// Day 18: the Shopify Admin API, faked for every host the tests start (Sync and stock never reach Shopify).
    public FakeShopifyAdmin Shopify { get; } = new();

    /// Day 22: the Razorpay API and the access provider, faked for every host the tests start.
    public FakeRazorpay Razorpay { get; } = new();
    public FakeAccessProvider Access { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(s =>
        {
            s.AddSingleton<IShopifyAdmin>(Shopify);
            s.AddSingleton<IRazorpay>(Razorpay);
            s.AddSingleton<IAccessProvider>(Access);
        });

    private static readonly object QueueLock = new();
    private static bool _queueCleared;

    /// The approval queue lists the 50 oldest waiting drafts, and the test database keeps every run's drafts, so
    /// once per run, before any test sends a request, drafts left waiting by earlier runs are marked Superseded.
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        lock (QueueLock)
        {
            if (_queueCleared) return host;
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            db.ReplyDrafts.IgnoreQueryFilters().Where(d => d.Status == DraftStatus.Pending)
                .ExecuteUpdate(u => u.SetProperty(d => d.Status, DraftStatus.Superseded)
                                     .SetProperty(d => d.Note, "Left waiting by an earlier test run."));
            _queueCleared = true;
        }
        return host;
    }

    public CrmFactory()
    {
        // environment variables are read when the service builds its configuration
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Seed__DemoData", "true");
        Environment.SetEnvironmentVariable("Internal__Key", InternalKey);   // no Messaging:BaseUrl, so sends stay dry runs
        Environment.SetEnvironmentVariable("Journeys__PollSeconds", "0");   // Day 9: tests run journey passes themselves
        Environment.SetEnvironmentVariable("Outbox__PollSeconds", "0");     // Day 10: tests run send passes themselves
        Environment.SetEnvironmentVariable("Voice__ToolKey", VoiceKey);
        Environment.SetEnvironmentVariable("ElevenLabs__HarbourlineAgentId", VoiceAgentId);
        Environment.SetEnvironmentVariable("Voice__WebhookSecret", WebhookSecret);
        Environment.SetEnvironmentVariable("CallList__PollSeconds", "0");   // Day 14: tests send the call list themselves
        Environment.SetEnvironmentVariable("Assistant__PollSeconds", "0");  // Day 31: tests run assistant passes themselves
        Environment.SetEnvironmentVariable("Voice__PollSeconds", "0");      // Day 32: tests work the voice notes off themselves
        Environment.SetEnvironmentVariable("Content__PollSeconds", "0");    // Day 33: tests write the planned posts themselves
        Environment.SetEnvironmentVariable("Research__PollSeconds", "0");   // Day 35: tests read the websites themselves
        Environment.SetEnvironmentVariable("Research__PauseMs", "0");
        Environment.SetEnvironmentVariable("WarRoom__PollSeconds", "0");    // Day 36: tests look for incidents themselves
        Environment.SetEnvironmentVariable("Shopify__Stores__northpaw__WebhookSecret", ShopifySecret);
        Environment.SetEnvironmentVariable("Commerce__PollSeconds", "0");   // Day 17: tests run commerce passes themselves
        Environment.SetEnvironmentVariable("Wholesale__PollSeconds", "0");  // Day 20: tests run reorder checks themselves
        Environment.SetEnvironmentVariable("Discounts__PollSeconds", "0");  // Day 21: tests look for suggestions themselves
        Environment.SetEnvironmentVariable("Razorpay__Accounts__northpaw__WebhookSecret", RazorpaySecret);   // Day 22
        Environment.SetEnvironmentVariable("ConnectionStrings__Crm",
            Environment.GetEnvironmentVariable("TEST_DB")
            ?? throw new InvalidOperationException("Set TEST_DB to a Postgres connection string for growthdesk_test."));
    }

    public HttpClient As(string email, string role)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(email, role));
        return client;
    }

    /// Day 8: for a second host built with WithWebHostBuilder (the scripted AI client), signed the same way.
    public static string TokenFor(string email, string role) => Token(email, role);

    /// Day 30: the token the gateway makes for one call from Claude: the same user, one workspace, "read" or "write".
    public HttpClient AsClaude(string email, string role, string workspace, string access)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ClaudeToken(email, role, workspace, access));
        return client;
    }

    public static string ClaudeToken(string email, string role, string workspace, string access) => Token(email, role,
        new Claim("mcp_ws", workspace), new Claim("mcp_access", access), new Claim("mcp_client", "Claude"));

    private static string Token(string email, string role, params Claim[] more)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "growthdesk",
            Audience = "growthdesk-api",
            Subject = new ClaimsIdentity((Claim[])
            [
                new Claim("sub", $"test-user-{email}"),   // stable, so the e-mail invite binds to the same id every run
                new Claim("email", email), new Claim("name", more.Length > 0 ? $"{email} (Claude)" : email),
                new Claim("role", role), .. more
            ]),
            IssuedAt = now, NotBefore = now, Expires = now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256)
        });
    }
}

/// One CrmFactory for every class in the collection (Day 4 added a second test class).
[CollectionDefinition(Name)]
public sealed class CrmCollection : ICollectionFixture<CrmFactory>
{
    public const string Name = "crm";
}
