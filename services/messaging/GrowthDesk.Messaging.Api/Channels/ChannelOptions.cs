namespace GrowthDesk.Messaging.Api.Channels;

// Settings for the outside services the channels use. Bound on Day 2; the senders arrive on Days 5-6
// (email, SMS, WhatsApp, Telegram) and Days 10-16 (voice). Secrets come from user-secrets locally,
// .env for the Docker stack and Render variables in production - never appsettings.json.

public sealed class TwilioOptions
{
    public string AccountSid { get; set; } = "";     // GrowthDesk subaccount, AC...
    public string ApiKeySid { get; set; } = "";      // SK...
    public string ApiKeySecret { get; set; } = "";
    public string FromNumber { get; set; } = "";     // bought on Day 10
    public string AuthToken { get; set; } = "";      // Day 6: checks the signature on Twilio's webhooks (API keys can't)
}

public sealed class BrevoOptions
{
    public string ApiKey { get; set; } = "";         // empty = keep using SMTP (Mailpit locally)
    public string SenderEmail { get; set; } = "hello@narasimhasn.com";
    public string SenderName { get; set; } = "GrowthDesk";
}

public sealed class WhatsAppOptions
{
    public string AppId { get; set; } = "";
    public string AppSecret { get; set; } = "";      // signs webhook payloads
    public string BusinessAccountId { get; set; } = "";
    public string PhoneNumberId { get; set; } = "";
    public string AccessToken { get; set; } = "";    // permanent system-user token, Day 5
    public string VerifyToken { get; set; } = "";    // our own random string for the webhook handshake, Day 5
    public string GraphApiVersion { get; set; } = "v24.0";
}

public sealed class TelegramOptions
{
    public string BotToken { get; set; } = "";
    public string AlertChatId { get; set; } = "";    // owner alerts: hot leads, failed webhooks
    public string WebhookSecret { get; set; } = "";  // Day 6: sent back by Telegram on every webhook (setWebhook secret_token)
}

public sealed class ElevenLabsOptions
{
    public string ApiKey { get; set; } = "";
    public string HarbourlineAgentId { get; set; } = "";
}
