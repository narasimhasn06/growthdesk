using System.Net.Http.Json;
using GrowthDesk.Crm.Api.Automations;

namespace GrowthDesk.Crm.Api.Journeys;

/// What a "tell the team" step sends to n8n. Only the contact's first name leaves the CRM; the link opens the contact.
public sealed record JourneyNotice(string Workspace, string WorkspaceName, string Journey, int Step, string Note,
    string ContactFirstName, string? LeadTitle, string? Stage, string? OwnerName, string? OwnerEmail, string Link);

public interface IJourneyNotifier
{
    /// Outcome is Notified, Skipped (n8n not set up) or Failed, with a line saying why.
    Task<(string Outcome, string Detail)> NotifyAsync(JourneyNotice notice, CancellationToken ct);
}

/// Posts the notice to the n8n journey webhook (Journeys:N8nWebhookUrl) with the shared key in X-GrowthDesk-Key,
/// which the workflow's Header Auth credential checks. The "GrowthDesk journey alerts" workflow emails the owner.
public sealed class N8nJourneyNotifier(IHttpClientFactory http, IConfiguration config, ILogger<N8nJourneyNotifier> log) : IJourneyNotifier
{
    public const string HttpClientName = "journeys";
    public const string Header = "X-GrowthDesk-Key";

    public async Task<(string Outcome, string Detail)> NotifyAsync(JourneyNotice notice, CancellationToken ct)
    {
        var url = config["Journeys:N8nWebhookUrl"];
        var key = config["Journeys:N8nWebhookKey"];
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key) || key.Length < 16)
            return ("Skipped", "No automation is set up for journeys (N8N_JOURNEY_WEBHOOK_URL and _KEY): nobody was told.");
        var who = AutomationRules.Say(AutomationRules.Platform(url));   // Day 23: n8n, Zapier or Make, whichever the URL is
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(notice) };
            req.Headers.Add(Header, key);
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            if (res.IsSuccessStatusCode)
                return ("Notified", $"{who} told {(notice.OwnerName is null ? "the team" : notice.OwnerName)}: {notice.Note}");
            var hint = (int)res.StatusCode switch
            {
                404 => $" Is the \"GrowthDesk journey alerts\" {(who == "Make" ? "scenario on" : who == "Zapier" ? "Zap on" : "workflow published")}?",
                401 or 403 => " The key does not match the one the workflow checks.",
                _ => "",
            };
            log.LogWarning("Journey webhook ({Platform}) answered {Status}", who, (int)res.StatusCode);
            return ("Failed", $"{who} answered {(int)res.StatusCode}.{hint}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Journey webhook ({Platform}) unreachable: {Reason}", who, ex.Message);
            return ("Failed", $"{who} could not be reached: " + ex.Message);
        }
    }
}
