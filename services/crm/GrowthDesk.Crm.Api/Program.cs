using System.Security.Claims;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Errors;
using GrowthDesk.Shared.Logging;
using Microsoft.EntityFrameworkCore;
using Serilog;

// CRM service. Day 3: workspaces (tenants), members and roles, pipelines and stages, contacts and leads.
// Day 4: lead intake (webhooks, samples, CSV import), E.164 phones, de-duplication, tags, round-robin routing.
// Day 5 adds scoring and consent.
var builder = WebApplication.CreateBuilder(args);
builder.AddGrowthDeskLogging<CrmDb>("crm");
builder.Services.AddScoped<WorkspaceAccess>();
builder.Services.AddScoped<IntakeService>();
builder.Services.AddDbContext<CrmDb>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Crm"),
    npg => npg.MigrationsHistoryTable("__EFMigrationsHistory", "crm")));
builder.Services.AddGrowthDeskJwt(builder.Configuration);
builder.Services.AddGrowthDeskErrors();
builder.Services.AddGrowthDeskAudit<CrmDb>();
builder.Services.AddSingleton(TimeProvider.System);

var app = builder.Build();

app.UseCorrelationId();
app.UseGrowthDeskErrors();
app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

// Smoke check kept from Day 1: the home page's service card and the gateway tests use it.
app.MapGet("/api/crm/ping", (ClaimsPrincipal user) => Results.Ok(new
{
    service = "crm",
    user = user.FindFirstValue("email") ?? user.FindFirstValue("sub"),
    roles = user.FindAll("role").Select(r => r.Value).ToArray()
})).RequireAuthorization(Policies.Read);

var workspace = app.MapWorkspaceEndpoints();
workspace.MapPipelineEndpoints();
workspace.MapContactEndpoints();
workspace.MapLeadEndpoints();
workspace.MapIntakeEndpoints();
app.MapHookEndpoints();   // public: /api/hooks/{ws}, guarded by the source key

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<CrmDb>().Database.MigrateAsync();
await CrmSeeder.RunAsync(app.Services, app.Configuration);
await CrmSeeder.UpgradeToDay4Async(app.Services);

app.Run();
