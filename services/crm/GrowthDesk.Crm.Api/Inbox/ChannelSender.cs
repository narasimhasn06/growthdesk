using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Inbox;

/// What the Messaging service is asked to send, and what it answers (Day 6, ADR 0003).
/// Day 9: a WhatsApp message outside the 24-hour reply window carries an approved template (name, language, body values).
public sealed record ChannelSendRequest(string Channel, string To, string? From, string? Subject, string Body,
    string WorkspaceName, Guid Reference, string? TemplateName = null, string? TemplateLanguage = null,
    IReadOnlyList<string>? TemplateParams = null);
public sealed record ChannelSendResult(string Result, string? ProviderId, string? Detail);

/// The real sender behind the Day 5 outbox: hands each message to the Messaging service, which owns the provider
/// keys (Brevo, Twilio, Meta, Telegram). With no Messaging:BaseUrl or Internal:Key (the tests, `dotnet run` alone)
/// it falls back to the dry run. Calls (the voice agent) are always a dry run until Days 10–16.
public sealed class ChannelSender(IHttpClientFactory http, IConfiguration config, CrmDb db, WorkspaceAccess access,
    DryRunSender dryRun, ILogger<ChannelSender> log) : IOutboundSender
{
    public const string HttpClientName = "messaging";

    public async Task<string> SendAsync(Contact contact, OutboundMessage message, CancellationToken ct)
    {
        var baseUrl = config["Messaging:BaseUrl"];
        var key = config[InternalKey.ConfigKey];
        if (string.IsNullOrWhiteSpace(baseUrl) || !InternalKey.IsUsable(key) || ChannelMap.ToMessage(message.Channel) is not { } channel)
            return await dryRun.SendAsync(contact, message, ct);

        var to = channel switch
        {
            MessageChannel.Email => contact.Email,
            MessageChannel.Telegram => contact.TelegramChatId,
            _ => contact.Phone,
        } ?? throw new ChannelRefusedException($"No {ChannelMap.Name(channel)} address for this contact.");
        var from = await db.InboxChannels.AsNoTracking()
            .Where(c => c.Channel == channel && c.Active).OrderBy(c => c.CreatedAt).Select(c => c.Address).FirstOrDefaultAsync(ct);
        var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == access.WorkspaceId).Select(w => w.Name).SingleAsync(ct);

        var request = new ChannelSendRequest(channel.ToString(), to, from, message.Subject ?? $"A message from {workspace}",
            message.Body, workspace, message.Id);
        // Day 9: inside the 24-hour window WhatsApp takes the message as written; outside it only an approved template.
        if (channel == MessageChannel.WhatsApp && !string.IsNullOrWhiteSpace(message.TemplateName))
        {
            var lastIn = await db.InboxMessages.AsNoTracking()
                .Where(m => m.ContactId == contact.Id && m.Channel == MessageChannel.WhatsApp && m.Direction == MessageDirection.In)
                .MaxAsync(m => (DateTime?)m.At, ct);
            if (UseTemplate(lastIn, DateTime.UtcNow))
                request = request with
                {
                    TemplateName = message.TemplateName, TemplateLanguage = message.TemplateLanguage ?? "en_GB",
                    TemplateParams = ReadParams(message.TemplateParams),
                };
        }
        ChannelSendResult? result;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/internal/channels/send")
            {
                Content = JsonContent.Create(request),
            };
            req.Headers.Add(InternalKey.Header, key);
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                throw new ChannelUnavailableException($"The Messaging service answered {(int)res.StatusCode}.");
            result = await res.Content.ReadFromJsonAsync<ChannelSendResult>(JsonSerializerOptions.Web, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ChannelUnavailableException("The Messaging service could not be reached: " + ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChannelUnavailableException("The Messaging service did not answer in time.");
        }

        if (result is null) throw new ChannelUnavailableException("The Messaging service sent an empty answer.");
        switch (result.Result)
        {
            case "Sent":
                message.ExternalId = InboxText.CutOrNull(result.ProviderId, 120);
                log.LogInformation("Message {Id} sent by {Channel}, provider id {ProviderId}", message.Id, channel, message.ExternalId);
                return result.Detail ?? $"Sent by {ChannelMap.Name(channel)}.";
            case "DryRun":
                return "Dry run: " + (result.Detail ?? "the channel is not set up.");
            default:
                throw new ChannelRefusedException(result.Detail ?? "The provider refused it.");
        }
    }

    /// Outside the reply window (or with no message from them at all) only a template gets through.
    internal static bool UseTemplate(DateTime? lastInboundUtc, DateTime nowUtc) =>
        lastInboundUtc is not { } last || nowUtc - last > SendPolicy.ReplyWindow;

    internal static IReadOnlyList<string>? ReadParams(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<string>>(json); }
        catch (JsonException) { return null; }
    }
}
