using System.Text;
using System.Text.Json;

namespace GrowthDesk.Crm.Api.Payments;

/// Day 22: what happened to someone's access, as the provider is told. Event: access.granted or access.revoked.
public sealed record AccessChange(string Event, Guid GrantId, string Workspace, Guid OfferId, string Offer, string Name, string? Email,
    DateTime? EndsAt, string? Reason, bool Sample, DateTime At);

/// State: Synced, Failed or Off (no provider: GrowthDesk's list is the only record).
public sealed record ProviderResult(string State, string Note);

/// Day 22: where access lives. A course or community platform (Kajabi, Skool, Whop) is told who to let in and who to take
/// out; GrowthDesk's own grant list is the record either way. The tests swap in a fake.
public interface IAccessProvider
{
    /// "GrowthDesk only", or "Webhook to hooks.example.com".
    string Describe(string slug);
    Task<ProviderResult> SendAsync(string slug, AccessChange change, CancellationToken ct);
}

/// With Access:Workspaces:{slug}:WebhookUrl set, each grant and revoke is POSTed there as JSON, signed with
/// Access:Workspaces:{slug}:WebhookSecret (X-GrowthDesk-Signature, HMAC-SHA256 hex of the body) when that is set. That is the
/// shape Zapier, Make or n8n catch and turn into "add member" / "remove member" on the real platform. Without a URL,
/// access is recorded in GrowthDesk only.
public sealed class WebhookAccessProvider(IHttpClientFactory http, IConfiguration config, ILogger<WebhookAccessProvider> log) : IAccessProvider
{
    public const string HttpClientName = "access-provider";
    public static string UrlKey(string slug) => $"Access:Workspaces:{slug}:WebhookUrl";
    public static string SecretKey(string slug) => $"Access:Workspaces:{slug}:WebhookSecret";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Describe(string slug) =>
        Uri.TryCreate(config[UrlKey(slug)], UriKind.Absolute, out var u) ? $"Webhook to {u.Host}" : "GrowthDesk only";

    public async Task<ProviderResult> SendAsync(string slug, AccessChange change, CancellationToken ct)
    {
        if (!Uri.TryCreate(config[UrlKey(slug)], UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
            return new ProviderResult("Off", "No access provider is set, so access is recorded in GrowthDesk only.");

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(change, Json));
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new("application/json");
        req.Headers.Add("X-GrowthDesk-Event", change.Event);
        req.Headers.Add("X-GrowthDesk-Delivery", $"{change.GrantId:N}-{change.Event}");
        if (config[SecretKey(slug)] is { Length: > 0 } secret) req.Headers.Add("X-GrowthDesk-Signature", PaymentRules.Sign(body, secret));
        try
        {
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            if (res.IsSuccessStatusCode) return new ProviderResult("Synced", $"{url.Host} answered {(int)res.StatusCode}.");
            log.LogWarning("Access provider for {Workspace} answered {Status} to {Event}", slug, (int)res.StatusCode, change.Event);
            return new ProviderResult("Failed", $"{url.Host} answered {(int)res.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Access provider for {Workspace} couldn't be reached: {Reason}", slug, ex.Message);
            return new ProviderResult("Failed", ex is TaskCanceledException ? $"{url.Host} took too long to answer." : $"{url.Host} couldn't be reached.");
        }
    }
}
