using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Shared.Security;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Messaging.Api.Channels;

/// Hands inbound messages and receipts to the CRM service, which files them in the contact's conversation
/// (ADR 0003). Throws when the CRM can't be reached, so the webhook answers 502 and the provider tries again.
public sealed class CrmClient(IHttpClientFactory http, IOptions<CrmOptions> crm, IConfiguration config, ILogger<CrmClient> log)
{
    public const string HttpClientName = "crm";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(crm.Value.BaseUrl) && InternalKey.IsUsable(config[InternalKey.ConfigKey]);

    /// The CRM's answer: Added, Duplicate or Ignored, with a reason.
    public async Task<string> FileAsync(Inbound message, CancellationToken ct)
    {
        var answer = await PostAsync("/internal/inbox/inbound", message, ct);
        var outcome = answer is { } a && a.TryGetProperty("outcome", out var o) ? o.GetString() ?? "?" : "?";
        var reason = answer is { } b && b.TryGetProperty("reason", out var r) ? r.GetString() : null;
        log.LogInformation("{Channel} message {Id} from {From}: {Outcome} ({Reason})",
            message.Channel, message.ExternalId, ChannelDispatcher.Mask(message.From), outcome, reason);
        return outcome;
    }

    /// Day 32: a voice note for the assistant. False when the CRM has no use for it (Asana isn't connected).
    public async Task<bool> TeamVoiceAsync(TeamVoice note, CancellationToken ct)
    {
        var answer = await PostAsync("/internal/assistant/voice", note, ct);
        var outcome = answer is { } a && a.TryGetProperty("outcome", out var o) ? o.GetString() : null;
        log.LogInformation("Voice note {Id} from the team: {Outcome}", note.ExternalId, outcome);
        return outcome is "Added" or "Duplicate";
    }

    public async Task ReceiptAsync(Receipt receipt, CancellationToken ct) =>
        await PostAsync("/internal/inbox/status", receipt, ct);

    /// Day 12: a call is coming in to `to`; the CRM says whom to ring.
    public async Task<CallPlan> CallIncomingAsync(string? to, string? from, CancellationToken ct)
    {
        var answer = await PostAsync("/internal/calls/incoming", new { account = to, from }, ct);
        return answer?.Deserialize<CallPlan>(System.Text.Json.JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The CRM sent an empty call plan.");
    }

    /// Day 12: how a call ended (answered or missed); the CRM logs it and texts back a missed one.
    public async Task CallCompletedAsync(CallReport report, CancellationToken ct)
    {
        var answer = await PostAsync("/internal/calls/completed", report, ct);
        var outcome = answer is { } a && a.TryGetProperty("outcome", out var o) ? o.GetString() ?? "?" : "?";
        log.LogInformation("Call {Sid} from {From} ({Outcome}): {Result}", report.CallSid, ChannelDispatcher.Mask(report.From ?? ""),
            report.Outcome, outcome);
    }

    private async Task<JsonElement?> PostAsync<T>(string path, T body, CancellationToken ct)
    {
        if (!IsConfigured) throw new InvalidOperationException("Crm:BaseUrl or Internal:Key is not set, so inbound messages can't be filed.");
        using var req = new HttpRequestMessage(HttpMethod.Post, crm.Value.BaseUrl.TrimEnd('/') + path) { Content = JsonContent.Create(body) };
        req.Headers.Add(InternalKey.Header, config[InternalKey.ConfigKey]);
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"The CRM service answered {(int)res.StatusCode} for {path}.");
        var text = await res.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text).RootElement.Clone();
    }
}
