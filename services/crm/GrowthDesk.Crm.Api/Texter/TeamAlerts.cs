using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Shared.Security;

namespace GrowthDesk.Crm.Api.Texter;

/// What the Messaging service answers for a team alert: one result per place it tried ("Sent", "Off" or "Failed: …").
public sealed record TeamAlertResult(string Telegram, string Slack)
{
    public static readonly TeamAlertResult Skipped = new("Off", "Off");
    public bool AnySent => Telegram == "Sent" || Slack == "Sent";
    public string Summary => $"Telegram: {Telegram}; Slack: {Slack}";
}

public interface ITeamAlerts
{
    Task<TeamAlertResult> SendAsync(string text, CancellationToken ct);
}

/// Day 11: a short alert for the team (a lead the AI texter qualified or handed over). The Messaging service owns the
/// keys: it posts to the team's Telegram chat (TELEGRAM_ALERT_CHAT_ID, through the GrowthDesk bot) and to a Slack
/// incoming webhook (TEAM_ALERTS_SLACK_WEBHOOK_URL). Only the lead's first name, the answers and a link leave the CRM.
/// With no Messaging service (the tests, `dotnet run` alone) nothing is sent.
public sealed class TeamAlerts(IHttpClientFactory http, IConfiguration config, ILogger<TeamAlerts> log) : ITeamAlerts
{
    public const string HttpClientName = "alerts";

    public async Task<TeamAlertResult> SendAsync(string text, CancellationToken ct)
    {
        var baseUrl = config["Messaging:BaseUrl"];
        var key = config[InternalKey.ConfigKey];
        if (string.IsNullOrWhiteSpace(baseUrl) || !InternalKey.IsUsable(key)) return TeamAlertResult.Skipped;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/internal/alerts/team")
            {
                Content = JsonContent.Create(new { text }),
            };
            req.Headers.Add(InternalKey.Header, key);
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return new($"Failed: the Messaging service answered {(int)res.StatusCode}", "Failed");
            return await res.Content.ReadFromJsonAsync<TeamAlertResult>(JsonSerializerOptions.Web, ct) ?? TeamAlertResult.Skipped;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Team alert not sent: {Reason}", ex.Message);
            return new("Failed: the Messaging service could not be reached", "Failed");
        }
    }
}
