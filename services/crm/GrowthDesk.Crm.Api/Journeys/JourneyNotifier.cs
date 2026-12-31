using System.Net.Http.Json;
using GrowthDesk.Crm.Api.Automations;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Journeys;

/// What a "tell the team" step sends to n8n. Only the contact's first name leaves the CRM; the link opens the contact.
/// Delivery (Day 36) is the same when a failed alert is replayed, so a workflow can leave out one that it has seen.
public sealed record JourneyNotice(string Workspace, string WorkspaceName, string Journey, int Step, string Note,
    string ContactFirstName, string? LeadTitle, string? Stage, string? OwnerName, string? OwnerEmail, string Link, string? Delivery = null)
{
    public static JourneyNotice For(Workspace ws, Journey journey, JourneyStep step, int number, JourneyContext context, Contact contact,
        Lead? lead, WorkspaceMember? owner, Guid enrollmentId, IConfiguration config) =>
        new(ws.Slug, ws.Name, journey.Name, number, JourneyRules.Render(step.Body, context), contact.FirstName, lead?.Title, lead?.Stage?.Name,
            owner?.DisplayName, owner?.Email,
            $"{(config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/')}/contacts/{contact.Id}", $"{enrollmentId:N}-{number}");
}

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
    /// Make checks a webhook's own API keys in this header, so for a Make hook the same key goes here too (Day 23).
    public const string MakeHeader = "x-make-apikey";

    public async Task<(string Outcome, string Detail)> NotifyAsync(JourneyNotice notice, CancellationToken ct)
    {
        var url = config["Journeys:N8nWebhookUrl"];
        var key = config["Journeys:N8nWebhookKey"];
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key) || key.Length < 16)
            return ("Skipped", "No automation is set up for journeys (N8N_JOURNEY_WEBHOOK_URL and _KEY): nobody was told.");
        var platform = AutomationRules.Platform(url);
        var who = AutomationRules.Say(platform);   // Day 23: n8n, Zapier or Make, whichever the URL is
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(notice) };
            req.Headers.Add(Header, key);
            if (notice.Delivery is { } delivery) req.Headers.Add("X-GrowthDesk-Delivery", delivery);
            if (platform == "Make") req.Headers.Add(MakeHeader, key);
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            if (res.IsSuccessStatusCode)
                return ("Notified", $"{who} told {(notice.OwnerName is null ? "the team" : notice.OwnerName)}: {notice.Note}");
            var hint = (int)res.StatusCode switch
            {
                404 => $" Is the \"GrowthDesk journey alerts\" {(who == "Make" ? "scenario on" : who == "Zapier" ? "Zap on" : "workflow published")}?",
                401 or 403 => who == "Make" ? " The key does not match the webhook's API key in Make." : " The key does not match the one the workflow checks.",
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
