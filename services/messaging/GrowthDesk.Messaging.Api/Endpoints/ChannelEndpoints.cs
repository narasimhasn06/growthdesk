using System.Text.Json;
using GrowthDesk.Messaging.Api.Channels;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Security;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Messaging.Api.Endpoints;

public sealed record TelegramFileRequest(string? FileId);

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
        app.MapPost("/internal/telegram/file", TelegramFile).AllowAnonymous();   // Day 32: a recording, for the CRM
        app.MapGet("/api/channels/status", Status).RequireAuthorization(Policies.Read);
        var hooks = app.MapGroup("/api/channels/hooks").AllowAnonymous();
        hooks.MapPost("/twilio/sms", TwilioSms);
        hooks.MapPost("/twilio/status", TwilioStatus);
        hooks.MapPost("/twilio/voice", TwilioVoice);            // Day 12: a call to the Twilio number
        hooks.MapPost("/twilio/voice/done", TwilioVoiceDone);   // Day 12: how the ringing ended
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

    /// Day 32: 404 when Telegram has no such file, 502 when it can't be reached.
    private static async Task<IResult> TelegramFile(TelegramFileRequest req, HttpRequest request, IConfiguration config, ChannelDispatcher channels,
        CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        var (bytes, status) = await channels.TelegramFileAsync(req.FileId ?? "", ct);
        return bytes is null ? Results.Problem("The file could not be fetched from Telegram.", statusCode: status) : Results.Bytes(bytes, "application/octet-stream");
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

    // ---- Twilio Voice (Day 12) ----

    /// A call comes in. The CRM says whom to ring (the workspace's "ring this phone first" number): Twilio dials it for
    /// 20 seconds and then calls /twilio/voice/done. With nobody to ring the call is missed straight away: the caller
    /// hears a short message and the CRM texts them back. Twilio signs this like the SMS webhooks.
    private static async Task<IResult> TwilioVoice(HttpRequest request, IOptions<TwilioOptions> twilio, IOptions<ChannelsOptions> o,
        CrmClient crm, ILoggerFactory logs, CancellationToken ct)
    {
        var (form, refused) = await TwilioFormAsync(request, twilio.Value, o.Value, logs, ct);
        if (refused is not null) return refused;
        ArgumentNullException.ThrowIfNull(form);   // never null once the request passed the checks
        var (to, from, sid) = (form.GetValueOrDefault("To"), form.GetValueOrDefault("From"), form.GetValueOrDefault("CallSid"));
        CallPlan plan;
        try { plan = await crm.CallIncomingAsync(to, from, ct); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
        {
            logs.CreateLogger("Channels").LogWarning("Call {Sid} not planned, the CRM is unreachable: {Reason}", sid, ex.Message);
            return TwiML(SayAndHangUp("Sorry, we can't take your call right now. Please try again later."));
        }
        if (plan.Action == "Ring" && !string.IsNullOrWhiteSpace(plan.ForwardTo))
        {
            var done = o.Value.PublicBaseUrl.TrimEnd('/') + "/api/channels/hooks/twilio/voice/done";
            return TwiML($"<Dial timeout=\"{plan.RingSeconds}\" action=\"{Xml(done)}\" method=\"POST\" callerId=\"{Xml(to)}\">" +
                $"<Number>{Xml(plan.ForwardTo)}</Number></Dial>");
        }
        if (plan.Action == "Missed")
            await ReportCallAsync(crm, logs, new CallReport(to, from, form.GetValueOrDefault("CallerName"), sid, "missed", plan.Reason, null, null), ct);
        return TwiML(SayAndHangUp(plan.Say));
    }

    /// Twilio's Dial action: DialCallStatus "completed" means someone answered; anything else is a missed call.
    private static async Task<IResult> TwilioVoiceDone(HttpRequest request, IOptions<TwilioOptions> twilio, IOptions<ChannelsOptions> o,
        CrmClient crm, ILoggerFactory logs, CancellationToken ct)
    {
        var (form, refused) = await TwilioFormAsync(request, twilio.Value, o.Value, logs, ct);
        if (refused is not null) return refused;
        ArgumentNullException.ThrowIfNull(form);   // never null once the request passed the checks
        var (to, from, sid) = (form.GetValueOrDefault("To"), form.GetValueOrDefault("From"), form.GetValueOrDefault("CallSid"));
        var status = form.GetValueOrDefault("DialCallStatus") ?? "no-answer";
        var answered = status == "completed";
        int? seconds = int.TryParse(form.GetValueOrDefault("DialCallDuration"), out var d) ? d : null;
        await ReportCallAsync(crm, logs, new CallReport(to, from, form.GetValueOrDefault("CallerName"), sid,
            answered ? "answered" : "missed", answered ? null : status, seconds, null), ct);
        if (answered) return TwiML("<Hangup/>");
        var say = "Sorry, nobody can take your call right now. We'll send you a text message so we can help.";
        try { say = (await crm.CallIncomingAsync(to, from, ct)).Say; }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException) { /* keep the default */ }
        return TwiML(SayAndHangUp(say));
    }

    /// The call is over for the caller either way, so a CRM that can't be reached is logged rather than retried.
    private static async Task ReportCallAsync(CrmClient crm, ILoggerFactory logs, CallReport report, CancellationToken ct)
    {
        try { await crm.CallCompletedAsync(report, ct); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            logs.CreateLogger("Channels").LogWarning("Call {Sid} not filed in the CRM: {Reason}", report.CallSid, ex.Message);
        }
    }

    private static IResult TwiML(string inner) =>
        Results.Text($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Response>{inner}</Response>", "text/xml");

    private static string SayAndHangUp(string say) => $"<Say voice=\"Polly.Amy\" language=\"en-GB\">{Xml(say)}</Say><Hangup/>";

    private static string Xml(string? text) => System.Security.SecurityElement.Escape(text ?? "") ?? "";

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

        if (TelegramPayload.TeamVoiceNote(root, telegram.Value.AlertChatId) is { } note)
        {
            try { if (await crm.TeamVoiceAsync(note, ct)) return Results.Ok(); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return CrmDown(logs, ex); }
        }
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
