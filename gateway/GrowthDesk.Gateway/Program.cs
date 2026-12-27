using System.Threading.RateLimiting;
using GrowthDesk.Gateway.Auth;
using GrowthDesk.Gateway.Connect;
using GrowthDesk.Gateway.Data;
using GrowthDesk.Gateway.Proxy;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Errors;
using GrowthDesk.Shared.Logging;
using GrowthDesk.Shared.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
builder.AddGrowthDeskLogging<IdentityDb>("gateway");

builder.Services.AddDbContext<IdentityDb>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Identity"),
    npg => npg.MigrationsHistoryTable("__EFMigrationsHistory", "identity")));

builder.Services.AddDataProtection()
    .SetApplicationName("GrowthDesk")
    .PersistKeysToDbContext<IdentityDb>();
builder.Services.AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 12;
        o.Password.RequireNonAlphanumeric = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.Lockout.AllowedForNewUsers = true;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<IdentityDb>()
    .AddSignInManager()
    .AddDefaultTokenProviders();          // includes the authenticator-app (TOTP) provider

builder.Services.AddGrowthDeskJwt(builder.Configuration);
builder.Services.AddGrowthDeskErrors();
builder.Services.AddGrowthDeskAudit<IdentityDb>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<MfaTokens>();
builder.Services.AddScoped<ConnectService>();   // Day 30: Claude's sign-in
var proxyHops = builder.Configuration.GetValue<int>("Proxy:Hops");          // 0 locally, 2 on Render (Vercel + Render)
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = Math.Max(proxyHops, 1);
    o.KnownIPNetworks.Clear();      // the proxies' addresses aren't fixed; trust exactly proxyHops entries
    o.KnownProxies.Clear();
});

var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o =>
{
    o.AddDefaultPolicy(p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
    // Day 6: the website chat widget runs on the customer's own site, so its routes take any origin, without cookies.
    o.AddPolicy("widget", p => p.AllowAnyOrigin().WithHeaders("Content-Type", "X-Chat-Session").WithMethods("GET", "POST"));
});

// Day 17: limits come from config so the end-to-end stack can sign in three users within a minute.
// Unset (as on Render) they stay at 5 sign-in calls and 120 requests per minute per IP.
var loginPerMinute = builder.Configuration.GetValue("RateLimits:LoginPerMinute", 5);
var requestsPerMinute = builder.Configuration.GetValue("RateLimits:RequestsPerMinute", 120);
// Day 15: the routes anyone can call without signing in get their own, tighter limits per visitor: lead forms, intake
// webhooks and the voice agent's tools (hooks), and the website chat widget (chat). Partners' webhooks to
// /api/channels/hooks keep the general limit, since Meta and Telegram send from a few shared addresses.
var hooksPerMinute = builder.Configuration.GetValue("RateLimits:HooksPerMinute", 60);
var chatPerMinute = builder.Configuration.GetValue("RateLimits:ChatPerMinute", 90);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.For(ctx, proxyHops > 0),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("hooks", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.For(ctx, proxyHops > 0),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = hooksPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("chat", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.For(ctx, proxyHops > 0),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = chatPerMinute, Window = TimeSpan.FromMinutes(1) }));
    // Day 15: a refused caller is told when to try again
    o.OnRejected = (ctx, _) =>
    {
        ctx.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.For(ctx, proxyHops > 0),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = requestsPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddTransforms(t => AgentsForwarding.Apply(t, builder.Configuration[InternalKey.ConfigKey]));   // Day 24

var app = builder.Build();

if (proxyHops > 0) app.UseForwardedHeaders();

app.UseCorrelationId();
app.UseGrowthDeskErrors();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Cross-Origin-Resource-Policy"] = "same-origin";   // Day 15 (ZAP): other sites can't embed API answers; CORS calls are unaffected
    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";   // the API serves JSON only
    h["Cache-Control"] = "no-store";                                              // no personal data in caches
    await next();
});
app.UseSerilogRequestLogging();
app.UseCors();
app.UseRateLimiter();
app.UseMiddleware<ConnectGate>();   // Day 30: /api/mcp, before the token check below
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapAuthEndpoints();
app.MapConnectEndpoints();
app.MapReverseProxy();

await IdentitySeeder.RunAsync(app.Services, app.Configuration);
app.Run();

public partial class Program;