using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Messaging.Api.Alerts;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Utils;

namespace GrowthDesk.Messaging.Api.Channels;

/// Sends one message through its provider (Day 6): email by Brevo or SMTP, SMS by Twilio, WhatsApp by the Meta Cloud
/// API, Telegram by the Bot API. The CRM has already checked consent and texting hours; this only checks that the
/// provider is set up and that live sending is allowed for the recipient (ChannelsOptions.LiveSend / TestRecipients).
public sealed class ChannelDispatcher(IHttpClientFactory http, IOptions<ChannelsOptions> channels, IOptions<SmtpOptions> smtp,
    IOptions<BrevoOptions> brevo, IOptions<TwilioOptions> twilio, IOptions<WhatsAppOptions> whatsApp,
    IOptions<TelegramOptions> telegram, ILogger<ChannelDispatcher> log)
{
    public const string HttpClientName = "channels";

    public async Task<SendResult> SendAsync(SendRequest r, CancellationToken ct)
    {
        var to = r.To?.Trim() ?? "";
        var body = r.Body ?? "";
        if (to.Length == 0 || body.Trim().Length == 0) return SendResult.Failed("A recipient and a message are needed.");
        try
        {
            var result = r.Channel?.ToLowerInvariant() switch
            {
                "email" => await EmailAsync(r, to, body, ct),
                "sms" => await SmsAsync(to, body, ct),
                "whatsapp" => await WhatsAppAsync(to, body, r, ct),
                "telegram" => await TelegramAsync(to, body, ct),
                _ => SendResult.Failed($"Unknown channel \"{r.Channel}\"."),
            };
            log.LogInformation("{Channel} message {Reference} to {To}: {Result} {ProviderId}",
                r.Channel, r.Reference, Mask(to), result.Result, result.ProviderId);
            return result;
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("{Channel} provider unreachable: {Reason}", r.Channel, ex.Message);
            return SendResult.Failed($"The {r.Channel} provider could not be reached: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return SendResult.Failed($"The {r.Channel} provider did not answer in time.");
        }
    }

    private bool Live(string to) => channels.Value.LiveSend || channels.Value.IsTestRecipient(to);

    private string LiveOffNote(string to) =>
        $"live sending is off for {Mask(to)}. Add it to CHANNELS_TEST_RECIPIENTS, or set CHANNELS_LIVE_SEND=true.";

    // ---- email ----

    private async Task<SendResult> EmailAsync(SendRequest r, string to, string body, CancellationToken ct)
    {
        if (!MailboxAddress.TryParse(to, out _)) return SendResult.Failed("That email address can't be used.");
        var subject = string.IsNullOrWhiteSpace(r.Subject) ? $"A message from {r.WorkspaceName}" : r.Subject.Trim();
        var replyTo = string.IsNullOrWhiteSpace(r.From) ? null : r.From.Trim();
        var name = string.IsNullOrWhiteSpace(r.WorkspaceName) ? "GrowthDesk" : r.WorkspaceName.Trim();

        if (Live(to) && !string.IsNullOrWhiteSpace(brevo.Value.ApiKey))
        {
            var payload = new Dictionary<string, object?>
            {
                ["sender"] = new { email = brevo.Value.SenderEmail, name },
                ["to"] = new[] { new { email = to } },
                ["subject"] = subject,
                ["textContent"] = body,
            };
            if (replyTo is not null) payload["replyTo"] = new { email = replyTo };
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email") { Content = JsonContent.Create(payload) };
            req.Headers.Add("api-key", brevo.Value.ApiKey);
            req.Headers.Add("accept", "application/json");
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            var json = await ReadJsonAsync(res, ct);
            if (!res.IsSuccessStatusCode) return SendResult.Failed($"Brevo refused it ({(int)res.StatusCode}): {Str(json, "message") ?? "no reason given"}");
            return SendResult.Sent(Str(json, "messageId"), "Sent by Brevo.");
        }

        var o = smtp.Value;
        if (string.IsNullOrWhiteSpace(o.Host)) return SendResult.DryRun("no SMTP server and " + LiveOffNote(to));
        var from = replyTo ?? MailboxAddress.Parse(o.From).Address;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(name, from));
        if (replyTo is not null) message.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.MessageId = MimeUtils.GenerateMessageId(from.Split('@')[^1]);
        message.Body = new TextPart("plain") { Text = body };
        var security = Enum.TryParse<SecureSocketOptions>(o.Security, true, out var parsed) ? parsed : SecureSocketOptions.StartTls;
        using var client = new SmtpClient { Timeout = 15000 };
        await client.ConnectAsync(o.Host, o.Port, security, ct);
        if (!string.IsNullOrEmpty(o.User)) await client.AuthenticateAsync(o.User, o.Password, ct);
        await client.SendAsync(FormatOptions.Default, message, ct);
        await client.DisconnectAsync(true, ct);
        return SendResult.Sent(message.MessageId, Live(to)
            ? "Sent by SMTP (no Brevo key)."
            : $"Sent to the SMTP server ({o.Host}): {LiveOffNote(to)}");
    }

    // ---- SMS (Twilio) ----

    private async Task<SendResult> SmsAsync(string to, string body, CancellationToken ct)
    {
        // One Twilio number per deployment for now: the workspace's SMS address only routes inbound texts.
        var o = twilio.Value;
        var from = o.FromNumber.Trim();
        if (o.AccountSid.Length == 0 || o.ApiKeySid.Length == 0 || o.ApiKeySecret.Length == 0)
            return SendResult.DryRun("Twilio is not set up (TWILIO_ACCOUNT_SID, TWILIO_API_KEY_SID, TWILIO_API_KEY_SECRET).");
        if (from.Length == 0)
            return SendResult.DryRun("Twilio has no number yet: buy one (Day 10) and set TWILIO_FROM_NUMBER.");
        if (!Live(to)) return SendResult.DryRun(LiveOffNote(to));

        var form = new Dictionary<string, string> { ["To"] = to, ["From"] = from, ["Body"] = body };
        if (PublicUrl("/api/channels/hooks/twilio/status") is { } callback) form["StatusCallback"] = callback;
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(o.AccountSid)}/Messages.json")
        {
            Content = new FormUrlEncodedContent(form),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{o.ApiKeySid}:{o.ApiKeySecret}")));
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var json = await ReadJsonAsync(res, ct);
        if (!res.IsSuccessStatusCode)
            return SendResult.Failed($"Twilio {Str(json, "code") ?? ((int)res.StatusCode).ToString()}: {Str(json, "message") ?? "refused"}");
        return SendResult.Sent(Str(json, "sid"), $"Sent by Twilio ({Str(json, "status") ?? "queued"}).");
    }

    // ---- WhatsApp (Meta Cloud API) ----

    private async Task<SendResult> WhatsAppAsync(string to, string body, SendRequest r, CancellationToken ct)
    {
        // One WhatsApp number per deployment for now (Meta's test number): the workspace's address routes inbound.
        var o = whatsApp.Value;
        var phoneNumberId = o.PhoneNumberId.Trim();
        if (o.AccessToken.Length == 0 || phoneNumberId.Length == 0)
            return SendResult.DryRun("WhatsApp is not set up (WHATSAPP_ACCESS_TOKEN, WHATSAPP_PHONE_NUMBER_ID).");
        if (!Live(to)) return SendResult.DryRun(LiveOffNote(to) + (string.IsNullOrWhiteSpace(r.TemplateName) ? "" : $" (template {r.TemplateName})"));

        var payload = WhatsAppPayload(to, body, r.TemplateName, r.TemplateLanguage, r.TemplateParams);
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.facebook.com/{o.GraphApiVersion}/{phoneNumberId}/messages") { Content = JsonContent.Create(payload) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.AccessToken);
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var json = await ReadJsonAsync(res, ct);
        if (!res.IsSuccessStatusCode) return SendResult.Failed(MetaError(json, (int)res.StatusCode));
        var id = json is { } j && j.TryGetProperty("messages", out var ms) && ms.ValueKind == JsonValueKind.Array && ms.GetArrayLength() > 0
            ? Str(ms[0], "id") : null;
        return SendResult.Sent(id, string.IsNullOrWhiteSpace(r.TemplateName) ? "Sent by WhatsApp." : $"Sent by WhatsApp (template {r.TemplateName}).");
    }

    /// The Cloud API body: a text message, or (Day 9) an approved template with its body values in order ({{1}}, {{2}}, ...).
    public static Dictionary<string, object> WhatsAppPayload(string to, string body, string? template, string? language,
        IReadOnlyList<string>? values)
    {
        var digits = new string(to.Where(char.IsAsciiDigit).ToArray());
        var payload = new Dictionary<string, object>
        {
            ["messaging_product"] = "whatsapp", ["recipient_type"] = "individual", ["to"] = digits,
        };
        if (string.IsNullOrWhiteSpace(template))
        {
            payload["type"] = "text";
            payload["text"] = new { preview_url = false, body };
            return payload;
        }
        var t = new Dictionary<string, object>
        {
            ["name"] = template.Trim(),
            ["language"] = new { code = string.IsNullOrWhiteSpace(language) ? "en_GB" : language.Trim() },
        };
        if (values is { Count: > 0 })
            t["components"] = new object[]
            {
                new { type = "body", parameters = values.Select(v => new { type = "text", text = v }).ToArray() },
            };
        payload["type"] = "template";
        payload["template"] = t;
        return payload;
    }

    /// Meta's error, in words the team can act on.
    public static string MetaError(JsonElement? json, int status)
    {
        var e = json is { } j && j.TryGetProperty("error", out var err) ? err : (JsonElement?)null;
        var code = e is { } x ? Str(x, "code") : null;
        var message = e is { } y ? Str(y, "message") : null;
        return code switch
        {
            "131047" => "More than 24 hours since they last wrote: WhatsApp only allows an approved template, and this message has none.",
            "132000" => "The template's number of values does not match its {{n}} placeholders in WhatsApp Manager.",
            "132001" => "WhatsApp has no approved template with this name and language: create it in WhatsApp Manager first.",
            "132015" or "132016" => "This WhatsApp template is paused or disabled by Meta.",
            "131030" => "On Meta's test number, add this number to the allowed recipients first (WhatsApp > API Setup > To).",
            "190" => "The WhatsApp access token has expired or is wrong: make a new one (WHATSAPP_ACCESS_TOKEN).",
            "131026" => "This number can't receive WhatsApp messages.",
            _ => $"WhatsApp {code ?? status.ToString()}: {message ?? "refused"}",
        };
    }

    // ---- Telegram ----

    private async Task<SendResult> TelegramAsync(string chatId, string body, CancellationToken ct)
    {
        var o = telegram.Value;
        if (o.BotToken.Length == 0) return SendResult.DryRun("Telegram is not set up (TELEGRAM_BOT_TOKEN).");
        if (!long.TryParse(chatId, out _)) return SendResult.DryRun("a simulated Telegram chat has nobody to send to.");
        // Telegram reaches only people who started the bot themselves, so it needs no test-recipient list.
        using var res = await http.CreateClient(HttpClientName).PostAsJsonAsync(
            $"https://api.telegram.org/bot{o.BotToken}/sendMessage", new { chat_id = chatId, text = body }, ct);
        var json = await ReadJsonAsync(res, ct);
        if (json is not { } j || !j.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            return SendResult.Failed($"Telegram: {(json is { } k ? Str(k, "description") : null) ?? "refused"}");
        var messageId = j.TryGetProperty("result", out var result) ? Str(result, "message_id") : null;
        return SendResult.Sent(messageId is null ? null : $"{chatId}:{messageId}", "Sent by Telegram.");
    }

    /// Day 11: a team alert to the owner's chat (Telegram:AlertChatId). "Sent", "Off" (not set up) or "Failed: …".
    /// The owner started the bot themselves, so live-send rules don't apply.
    public async Task<string> TeamTelegramAsync(string text, CancellationToken ct)
    {
        var chatId = telegram.Value.AlertChatId.Trim();
        if (chatId.Length == 0 || telegram.Value.BotToken.Length == 0) return "Off";
        if (!long.TryParse(chatId, out _)) return "Failed: TELEGRAM_ALERT_CHAT_ID must be a number";
        try
        {
            var result = await TelegramAsync(chatId, text, ct);
            return result.Result == "Sent" ? "Sent" : $"Failed: {result.Detail}";
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("Team alert to Telegram not sent: {Reason}", ex.Message);
            return "Failed: Telegram could not be reached";
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return "Failed: Telegram did not answer in time";
        }
    }

    /// Day 32: a file someone sent the bot: getFile gives its path, then the download. (null, status) when it didn't work.
    /// The address holds the bot's token, so it is never logged or passed on.
    public async Task<(byte[]? Bytes, int Status)> TelegramFileAsync(string fileId, CancellationToken ct)
    {
        const int max = 5 * 1024 * 1024;
        var token = telegram.Value.BotToken;
        if (token.Length == 0 || fileId.Length == 0) return (null, StatusCodes.Status404NotFound);
        try
        {
            var client = http.CreateClient(HttpClientName);
            using var info = await client.PostAsJsonAsync($"https://api.telegram.org/bot{token}/getFile", new { file_id = fileId }, ct);
            var json = await ReadJsonAsync(info, ct);
            var path = json is { } j && j.TryGetProperty("result", out var r) ? Str(r, "file_path") : null;
            if (path is null || path.Contains("..", StringComparison.Ordinal))
            {
                log.LogWarning("Telegram file not found ({Status}): {Reason}", (int)info.StatusCode, json is { } k ? Str(k, "description") : null);
                return (null, info.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotFound
                    ? StatusCodes.Status404NotFound : StatusCodes.Status502BadGateway);
            }
            using var file = await client.GetAsync($"https://api.telegram.org/file/bot{token}/{path}", HttpCompletionOption.ResponseHeadersRead, ct);
            if (!file.IsSuccessStatusCode || file.Content.Headers.ContentLength > max) return (null, StatusCodes.Status502BadGateway);
            var bytes = await file.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length > max ? (null, StatusCodes.Status502BadGateway) : (bytes, StatusCodes.Status200OK);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Telegram file not fetched: {Reason}", ex.GetType().Name);
            return (null, StatusCodes.Status502BadGateway);
        }
    }

    // ---- status ----

    public IReadOnlyList<ProviderStatus> Status()
    {
        var t = twilio.Value;
        var w = whatsApp.Value;
        var g = telegram.Value;
        return
        [
            new("Email", string.IsNullOrWhiteSpace(brevo.Value.ApiKey) ? "SMTP" : "Brevo + SMTP", true,
                string.IsNullOrWhiteSpace(brevo.Value.ApiKey)
                    ? $"Every email goes to SMTP ({smtp.Value.Host})."
                    : $"Brevo for live recipients, SMTP ({smtp.Value.Host}) for the rest.", null),
            new("Sms", "Twilio", t.AccountSid.Length > 0 && t.ApiKeySid.Length > 0 && t.FromNumber.Length > 0,
                t.FromNumber.Length == 0 ? "No number yet (Day 10)." : t.AuthToken.Length == 0 ? "Sending only: set TWILIO_AUTH_TOKEN to receive." : "Ready.",
                PublicUrl("/api/channels/hooks/twilio/sms")),
            new("WhatsApp", "Meta Cloud API", w.AccessToken.Length > 0 && w.PhoneNumberId.Length > 0,
                (w.AccessToken.Length == 0 || w.PhoneNumberId.Length == 0 ? "Sending needs WHATSAPP_ACCESS_TOKEN and WHATSAPP_PHONE_NUMBER_ID. " : "Sending ready. ")
                + (w.AppSecret.Length == 0 || w.VerifyToken.Length == 0 ? "Receiving needs WHATSAPP_APP_SECRET and WHATSAPP_VERIFY_TOKEN." : "Receiving ready."),
                PublicUrl("/api/channels/hooks/whatsapp")),
            new("Telegram", "Bot API", g.BotToken.Length > 0,
                g.BotToken.Length == 0 ? "No bot yet (TELEGRAM_BOT_TOKEN)." : g.WebhookSecret.Length == 0 ? "Set TELEGRAM_WEBHOOK_SECRET to receive." : "Ready.",
                PublicUrl("/api/channels/hooks/telegram")),
        ];
    }

    private string? PublicUrl(string path) =>
        string.IsNullOrWhiteSpace(channels.Value.PublicBaseUrl) ? null : channels.Value.PublicBaseUrl.TrimEnd('/') + path;

    // ---- helpers ----

    private static async Task<JsonElement?> ReadJsonAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var text = await res.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    internal static string? Str(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    /// "+447700900101" → "+44…101"; "olivia@example.com" → "o***@example.com". Never the whole address in logs.
    public static string Mask(string to)
    {
        var at = to.IndexOf('@');
        if (at > 0) return to[0] + "***" + to[at..];
        return to.Length < 6 ? "***" : to[..3] + "…" + to[^3..];
    }
}
