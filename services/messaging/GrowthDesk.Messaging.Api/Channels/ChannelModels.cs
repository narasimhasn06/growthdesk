namespace GrowthDesk.Messaging.Api.Channels;

/// The CRM's request to send one message (POST /internal/channels/send). From is the workspace's address on that
/// channel (mailbox, Twilio number, WhatsApp phone number id); empty means the configured default.
/// Day 9: TemplateName (with its language and body values) sends a WhatsApp message as an approved template, which
/// WhatsApp needs outside the 24-hour window. The CRM decides when; Body stays the text the inbox shows.
public sealed record SendRequest(string? Channel, string? To, string? From, string? Subject, string? Body,
    string? WorkspaceName, Guid? Reference, string? TemplateName = null, string? TemplateLanguage = null,
    IReadOnlyList<string>? TemplateParams = null);

/// Sent: the provider accepted it (ProviderId is its message id). DryRun: not sent, and Detail says why.
/// Failed: the provider refused it, and Detail says why.
public sealed record SendResult(string Result, string? ProviderId, string? Detail)
{
    public static SendResult Sent(string? providerId, string detail) => new("Sent", providerId, detail);
    public static SendResult DryRun(string detail) => new("DryRun", null, detail);
    public static SendResult Failed(string detail) => new("Failed", null, detail.Length <= 200 ? detail : detail[..199] + "…");
}

/// One message from outside, turned into the shape the CRM files (see the CRM's InboundMessage).
public sealed record Inbound(string Channel, string Account, string From, string? FromName, string? Subject, string Body,
    string? ExternalId, DateTime? At, string? SharedPhone = null);

/// Day 32: a voice note from the team's own chat, for the assistant instead of the inbox.
public sealed record TeamVoice(string ExternalId, string FileId, string? MimeType, int Seconds, string? By, DateTime? At);

/// A delivery receipt: Sent, Delivered, Read or Failed.
public sealed record Receipt(string Channel, string ExternalId, string Status, string? Detail);

/// How one provider is set up, for GET /api/channels/status and the run script.
public sealed record ProviderStatus(string Channel, string Provider, bool Ready, string Note, string? Webhook);

/// Day 12: what the CRM says to do with a call to a workspace's number (Ring ForwardTo, or Missed: say Say and hang up;
/// Ignored: nobody uses the number), and how a call ended.
public sealed record CallPlan(string Action, string? ForwardTo, int RingSeconds, string Say, string? Reason);
public sealed record CallReport(string? Account, string? From, string? FromName, string? CallSid, string? Outcome, string? Reason,
    int? DurationSeconds, DateTime? At);
