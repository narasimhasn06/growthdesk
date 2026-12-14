using System.Security.Claims;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Errors;
using GrowthDesk.Shared.Logging;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.AddGrowthDeskLogging<CrmDb>("crm");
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

// Day 1 smoke check: proves web -> gateway -> CRM service and the shared JWT check.
// Day 3 replaces it with the real CRM endpoints.
app.MapGet("/api/crm/ping", (ClaimsPrincipal user) => Results.Ok(new
{
    service = "crm",
    user = user.FindFirstValue("email") ?? user.FindFirstValue("sub"),
    roles = user.FindAll("role").Select(r => r.Value).ToArray()
})).RequireAuthorization(Policies.Read);

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<CrmDb>().Database.MigrateAsync();

app.Run();
