using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GrowthDesk.Crm.Api.Payments;

public sealed record RzpLinkRequest(long Amount, string Currency, string Description, string ReferenceId, string Name, string? Email,
    string? Contact, DateTime ExpireBy, IReadOnlyDictionary<string, string> Notes);
public sealed record RzpLinkCreated(string Id, string ShortUrl, string Status);

/// Razorpay refused, or couldn't be reached. The message is safe to show.
public sealed class RazorpayException(string message) : Exception(message);

/// Day 22: the Razorpay API, as far as GrowthDesk uses it: creating a payment link. Faked in the tests.
public interface IRazorpay
{
    bool Configured(string slug);
    Task<RzpLinkCreated> CreateLinkAsync(string slug, RzpLinkRequest request, CancellationToken ct);
}

/// Calls https://api.razorpay.com/v1/payment_links with the workspace's key id and secret (basic auth). Test keys
/// (rzp_test_…) make test-mode links: the payment page takes Razorpay's test cards and UPI ids, and no money moves.
public sealed class RazorpayClient(IHttpClientFactory http, IConfiguration config) : IRazorpay
{
    public const string HttpClientName = "razorpay";
    private const string Api = "https://api.razorpay.com/v1/payment_links";

    public bool Configured(string slug) =>
        !string.IsNullOrWhiteSpace(config[PaymentRules.KeyIdKey(slug)]) && !string.IsNullOrWhiteSpace(config[PaymentRules.KeySecretKey(slug)]);

    public async Task<RzpLinkCreated> CreateLinkAsync(string slug, RzpLinkRequest r, CancellationToken ct)
    {
        var id = config[PaymentRules.KeyIdKey(slug)]?.Trim();
        var secret = config[PaymentRules.KeySecretKey(slug)]?.Trim();
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret)) throw new RazorpayException("Razorpay keys aren't set for this workspace.");

        var customer = new Dictionary<string, string> { ["name"] = r.Name };
        if (r.Email is not null) customer["email"] = r.Email;
        if (r.Contact is not null) customer["contact"] = r.Contact;
        var body = new Dictionary<string, object?>
        {
            ["amount"] = r.Amount, ["currency"] = r.Currency, ["accept_partial"] = false, ["description"] = PaymentRules.Cut(r.Description, 2048),
            ["reference_id"] = r.ReferenceId, ["customer"] = customer, ["notify"] = new { sms = false, email = false },
            ["reminder_enable"] = false, ["notes"] = r.Notes, ["expire_by"] = new DateTimeOffset(r.ExpireBy, TimeSpan.Zero).ToUnixTimeSeconds(),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, Api) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{id}:{secret}")));

        HttpResponseMessage res;
        try { res = await http.CreateClient(HttpClientName).SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new RazorpayException($"Razorpay couldn't be reached: {ex.Message}"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new RazorpayException("Razorpay took too long to answer."); }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) throw new RazorpayException(ErrorOf(text, (int)res.StatusCode));
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var linkId = root.TryGetProperty("id", out var i) ? i.GetString() : null;
            var url = root.TryGetProperty("short_url", out var u) ? u.GetString() : null;
            if (string.IsNullOrEmpty(linkId) || string.IsNullOrEmpty(url)) throw new RazorpayException("Razorpay's answer had no link id or URL.");
            return new RzpLinkCreated(linkId, url, root.TryGetProperty("status", out var s) ? s.GetString() ?? "created" : "created");
        }
    }

    /// Razorpay's errors: { "error": { "code": "BAD_REQUEST_ERROR", "description": "..." } }.
    internal static string ErrorOf(string text, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("description", out var d) && d.GetString() is { Length: > 0 } msg)
                return status == 401 ? $"Razorpay refused the keys: {msg}" : $"Razorpay: {msg}";
        }
        catch (JsonException) { }
        return status == 401 ? "Razorpay refused the keys (401). Check the key id and secret." : $"Razorpay answered {status}.";
    }
}
