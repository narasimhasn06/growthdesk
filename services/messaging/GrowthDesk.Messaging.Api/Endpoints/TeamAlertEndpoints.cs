using System.Net.Http.Json;
using GrowthDesk.Messaging.Api.Channels;
using GrowthDesk.Messaging.Api.Data;
using GrowthDesk.Shared.Security;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Messaging.Api.Endpoints;

public sealed record TeamAlertRequest(string? Text);
public sealed record TeamAlertResponse(string Telegram, string Slack);

/// Slack for team alerts (Day 11). Separate from Support:SlackWebhookUrl so alerts can go to their own channel.
public sealed class TeamAlertsOptions
{
    public string SlackWebhookUrl { get; set; } = "";
}

/// Day 11: /internal/alerts/team. The CRM's AI texter tells the team about a lead it qualified or handed over: to the
/// owner's Telegram chat (Telegram:AlertChatId, through the GrowthDesk bot) and to a Slack incoming webhook
/// (TeamAlerts:SlackWebhookUrl). Each is "Off" until set up. Shared key, not routed by the gateway.
public static class TeamAlertEndpoints
{
    public static void MapTeamAlertEndpoints(this WebApplication app) =>
        app.MapPost("/internal/alerts/team", Send).AllowAnonymous();

    private static async Task<IResult> Send(TeamAlertRequest req, HttpRequest request, IConfiguration config, ChannelDispatcher channels,
        IOptions<TeamAlertsOptions> options, IHttpClientFactory http, MessagingDb db, TimeProvider clock, ILoggerFactory logs,
        CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        var text = (req.Text ?? "").Trim();
        if (text.Length == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["Write the alert."] });
        if (text.Length > 1000) text = text[..999] + "…";
        var log = logs.CreateLogger("TeamAlerts");

        var telegram = await channels.TeamTelegramAsync(text, ct);

        var slack = "Off";
        var url = options.Value.SlackWebhookUrl;
        if (url.Length > 0)
        {
            try
            {
                using var res = await http.CreateClient("slack").PostAsJsonAsync(url, new { text }, ct);
                slack = res.IsSuccessStatusCode ? "Sent" : $"Failed: Slack answered {(int)res.StatusCode}";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                slack = "Failed: Slack could not be reached";
                log.LogWarning("Team alert to Slack not sent: {Reason}", ex.Message);
            }
        }

        var firstLine = text.Split('\n', 2)[0];
        db.History.Add(new AlertHistory
        {
            At = clock.GetUtcNow().UtcDateTime, Kind = "Team", Key = $"Team:{Guid.NewGuid():N}",
            Subject = firstLine.Length <= 200 ? firstLine : firstLine[..199] + "…",
            Recipients = (telegram == "Sent" ? 1 : 0) + (slack == "Sent" ? 1 : 0),
            Result = telegram == "Sent" || slack == "Sent" ? "Sent" : telegram == "Off" && slack == "Off" ? "No recipients" : "Failed",
        });
        await db.SaveChangesAsync(ct);
        log.LogInformation("Team alert: Telegram {Telegram}, Slack {Slack}", telegram, slack);
        return Results.Ok(new TeamAlertResponse(telegram, slack));
    }
}
