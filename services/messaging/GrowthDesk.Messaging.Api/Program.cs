using GrowthDesk.Messaging.Api.Alerts;
using GrowthDesk.Messaging.Api.Channels;
using GrowthDesk.Messaging.Api.Data;
using GrowthDesk.Messaging.Api.Endpoints;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Errors;
using GrowthDesk.Shared.Logging;
using Microsoft.EntityFrameworkCore;
using Serilog;

// Messaging service. Day 1: error-alert emails, alert recipients and report-a-problem.
// Day 6 adds the channels (email, SMS, WhatsApp, Telegram, web chat). Consent and texting hours live in the CRM
// service (Day 5, ADR 0002); messages are sent only after the CRM's send check allows them.
var builder = WebApplication.CreateBuilder(args);
builder.AddGrowthDeskLogging<MessagingDb>("messaging");
builder.Services.AddDbContext<MessagingDb>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Messaging"),
    npg => npg.MigrationsHistoryTable("__EFMigrationsHistory", "messaging")));
builder.Services.AddGrowthDeskJwt(builder.Configuration);
builder.Services.AddGrowthDeskErrors();
builder.Services.AddGrowthDeskAudit<MessagingDb>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<AlertOptions>(builder.Configuration.GetSection("Alerts"));
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.Configure<SupportOptions>(builder.Configuration.GetSection("Support"));
builder.Services.Configure<TwilioOptions>(builder.Configuration.GetSection("Twilio"));
builder.Services.Configure<BrevoOptions>(builder.Configuration.GetSection("Brevo"));
builder.Services.Configure<WhatsAppOptions>(builder.Configuration.GetSection("WhatsApp"));
builder.Services.Configure<TelegramOptions>(builder.Configuration.GetSection("Telegram"));
builder.Services.Configure<ElevenLabsOptions>(builder.Configuration.GetSection("ElevenLabs"));
builder.Services.AddHttpClient("slack", c => c.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddScoped<MailSender>();
builder.Services.AddHostedService<AlertWorker>();

var app = builder.Build();

app.UseCorrelationId();
app.UseGrowthDeskErrors();
app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapNotificationEndpoints();
app.MapSupportEndpoints();

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<MessagingDb>().Database.MigrateAsync();

app.Run();
