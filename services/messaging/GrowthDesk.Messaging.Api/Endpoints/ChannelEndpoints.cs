using System.Text.Json;
using GrowthDesk.Messaging.Api.Channels;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Security;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Messaging.Api.Endpoints;

/// Day 6 channel endpoints.
/// - /api/channels/hooks/...: the providers' webhooks, public through the gateway, each checked by its own signature:
///   Twilio (X-Twilio-Signature with TWILIO_AUTH_TOKEN), Meta (X-Hub-Signature-256 with WHATSAPP_APP_SECRET) and
///   Telegram (the secret token set with setWebhook). A provider whose secret isn't set gets 503: never an unchecked webhook.
/// - /internal/channels/send: the CRM's outbox sends through here (shared key, not routed by the gateway).
/// - /api/channels/status: which providers are ready, for the team.
public static class ChannelEndpoints
{
    private const int MaxBody = 512 * 1024;

    public static void MapChannelEndpoints(this WebApplication app)
    {
        app.MapPost("/internal/channels/send", Send).AllowAnonymous();
        app.MapGet("/api/channels/status", Status).RequireAuthorization(Policies.Read);
        var hooks = app.MapGroup("/api/channels/hooks").AllowAnonymous();
        hooks.MapPost("/twilio/sms", TwilioSms);
        hooks.MapPost("/twilio/status", TwilioStatus);
        hooks.MapGet("/whatsapp", WhatsAppVerify);
        hooks.MapPost("/whatsapp", WhatsApp);
        hooks.MapPost("/telegram", Telegram);
    }

    private static async Task<IResult> Send(SendRequest req, HttpRequest request, IConfiguration config, ChannelDispatcher channels,
        CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        return Results.Ok(await channels.SendAsync(req, ct));
    }

    private static IResult Status(ChannelDispatcher channels, IOptions<ChannelsOptions> o, IOptions<ImapOptions> imap) =>
        Results.Ok(new
        {
            liveSend = o.Value.LiveSend,
            testRecipients = o.Value.Recipients().Count(),
            publicBaseUrl = string.IsNullOrWhiteSpace(o.Value.PublicBaseUrl) ? null : o.Value.PublicBaseUrl,
            imap = string.IsNullOrWhiteSpace(imap.Value.Host) ? null : new { imap.Value.Host, mailbox = imap.Value.MailboxAddress },
            providers = channels.Status(),
        });

    // ---- Twilio ----

    private static async Task<IResult> TwilioSms(HttpRequest request, IOptions<TwilioOptions> twilio, IOptions<ChannelsOptions> o,
        CrmClient crm, ILoggerFactory logs, CancellationToken ct)
    {
        var (form, refused) = await TwilioFormAsync(request, twilio.Value, o.Value, logs, ct);
        if (refused is not null) return refused;
        var inbound = TwilioPayload.ParseSms(form!);
        if (inbound is not null)
        {
            try { await crm.FileAsync(inbound, ct); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return CrmDown(logs, ex); }
        }
        return Results.Text("<Response/>", "text/xml");   // empty TwiML: no automatic reply
    }

    private static async Task<IResult> TwilioStatus(HttpRequest request, IOptions<TwilioOptions> twilio, IOptions<ChannelsOptions> o,
        CrmClient crm, ILoggerFactory logs, CancellationToken ct)
    {
        var (form, refused) = await TwilioFormAsync(request, twilio.Value, o.Value, logs, ct);
        if (refused is not null) return refused;
        if (TwilioPayload.ParseStatus(form!) is { } receipt)
        {
            try { await crm.ReceiptAsync(receipt, ct); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return CrmDown(logs, ex); }
        }
        return Results.NoContent();
    }

    /// Reads Twilio's form and checks its signature against the public URL Twilio called.
    private static async Task<(Dictionary<string, string>?, IResult?)> TwilioFormAsync(HttpRequest request, TwilioOptions twilio,
        ChannelsOptions o, ILoggerFactory logs, CancellationToken ct)
    {
        if (twilio.AuthToken.Length == 0 || o.PublicBaseUrl.Length == 0)
            return (null, NotSetUp("Twilio webhooks need TWILIO_AUTH_TOKEN and PUBLIC_WEBHOOK_BASE_URL."));
        if (!request.HasFormContentType || request.ContentLength > MaxBody) return (null, Results.BadRequest());
        var form = (await request.ReadFormAsync(ct)).ToDictionary(p => p.Key, p => p.Value.ToString());
        var url = o.PublicBaseUrl.TrimEnd('/') + request.Path + request.QueryString;
        if (!TwilioSignature.IsValid(twilio.AuthToken, url, form, request.Headers[TwilioSignature.Header].FirstOrDefault()))
        {
            logs.CreateLogger("Channels").LogWarning("Twilio webhook refused: bad signature for {Url}", url);
            return (null, Results.Problem("Bad signature.", statusCode: StatusCodes.Status403Forbidden));
        }
        return (form, null);
    }

    // ---- WhatsApp (Meta) ----

    /// Meta's one-time handshake when the webhook URL is saved: echo hub.challenge if the verify token matches.
    private static IResult WhatsAppVerify(HttpRequest request, IOptions<WhatsAppOptions> wa)
    {
        var q = request.Query;
        var token = wa.Value.VerifyToken;
        if (token.Length == 0) return NotSetUp("Set WHATSAPP_VERIFY_TOKEN first.");
        return q["hub.mode"] == "subscribe" && q["hub.verify_token"] == token
            ? Results.Text(q["hub.challenge"].ToString(), "text/plain")
            : Results.Problem("Wrong verify token.", statusCode: StatusCodes.Status403Forbidden);
    }

    private static async Task<IResult> WhatsApp(HttpRequest request, IOptions<WhatsAppOptions> wa, CrmClient crm, ILoggerFactory logs,
        CancellationToken ct)
    {
        if (wa.Value.AppSecret.Length == 0) return NotSetUp("WhatsApp webhooks need WHATSAPP_APP_SECRET.");
        var body = await ReadBodyAsync(request, ct);
        if (body is null) return Results.Problem("The payload is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
        if (!MetaSignature.IsValid(wa.Value.AppSecret, body, request.Headers[MetaSignature.Header].FirstOrDefault()))
        {
            logs.CreateLogger("Channels").LogWarning("WhatsApp webhook refused: bad signature");
            return Results.Problem("Bad signature.", statusCode: StatusCodes.Status401Unauthorized);
        }
        JsonElement root;
        try { root = JsonDocument.Parse(body).RootElement.Clone(); }
        catch (JsonException) { return Results.BadRequest(); }

        var (messages, receipts) = WhatsAppPayload.Parse(root);
        try
        {
            foreach (var m in messages) await crm.FileAsync(m, ct);
            foreach (var r in receipts) await crm.ReceiptAsync(r, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return CrmDown(logs, ex); }
        return Results.Ok();
    }

    // ---- Telegram ----

    private static async Task<IResult> Telegram(HttpRequest request, IOptions<TelegramOptions> telegram, CrmClient crm,
        ILoggerFactory logs, CancellationToken ct)
    {
        var secret = telegram.Value.WebhookSecret;
        if (secret.Length == 0) return NotSetUp("Telegram webhooks need TELEGRAM_WEBHOOK_SECRET.");
        var given = request.Headers["X-Telegram-Bot-Api-Secret-Token"].FirstOrDefault() ?? "";
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(secret)))
            return Results.Problem("Bad secret token.", statusCode: StatusCodes.Status401Unauthorized);
        var body = await ReadBodyAsync(request, ct);
        if (body is null) return Results.Problem("The payload is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
        JsonElement root;
        try { root = JsonDocument.Parse(body).RootElement.Clone(); }
        catch (JsonException) { return Results.BadRequest(); }

        if (TelegramPayload.Parse(root) is { } inbound)
        {
            try { await crm.FileAsync(inbound, ct); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return CrmDown(logs, ex); }
        }
        return Results.Ok();   // Telegram retries anything else, so edits and group messages are simply acknowledged
    }

    // ---- helpers ----

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBody) return null;
        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);
        return ms.Length > MaxBody ? null : ms.ToArray();
    }

    private static IResult NotSetUp(string what) =>
        Results.Problem($"This webhook is not set up yet. {what}", statusCode: StatusCodes.Status503ServiceUnavailable);

    /// The CRM couldn't file it: 502, so the provider sends it again later.
    private static IResult CrmDown(ILoggerFactory logs, Exception ex)
    {
        logs.CreateLogger("Channels").LogWarning("Inbound message not filed, the provider will retry: {Reason}", ex.Message);
        return Results.Problem("Could not file the message right now.", statusCode: StatusCodes.Status502BadGateway);
    }
}
