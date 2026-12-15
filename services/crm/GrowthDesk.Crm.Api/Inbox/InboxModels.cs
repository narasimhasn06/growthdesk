using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Inbox;

/// One message from outside, in the shape every channel is turned into by the Messaging service (Day 6):
/// Account is the business side (mailbox, Twilio number, WhatsApp phone number id, "bot", widget key),
/// From is the person (email, E.164 phone, Telegram chat id). SharedPhone is a phone the person shared in Telegram.
public sealed record InboundMessage(string? Channel, string? Account, string? From, string? FromName, string? Subject,
    string? Body, string? ExternalId, DateTime? At, string? SharedPhone);

/// Added: a new message in a thread. Duplicate: the provider sent the same message id again (a retry).
/// Ignored: nothing to keep (an empty message, or no way to know who sent it).
public sealed record InboundResult(string Outcome, string Reason, Guid? ConversationId = null, Guid? ContactId = null,
    Guid? MessageId = null, bool NewContact = false, bool OptedOut = false);

/// A delivery receipt from a provider: Sent, Delivered, Read or Failed for one of our messages.
public sealed record StatusUpdate(string? Channel, string? ExternalId, string? Status, string? Detail);

/// The four channels with consent rules line up with ConsentChannel; WebChat has no consent of its own
/// and Call has no inbox messages.
public static class ChannelMap
{
    public static ConsentChannel? ToConsent(MessageChannel c) => c switch
    {
        MessageChannel.Email => ConsentChannel.Email,
        MessageChannel.Sms => ConsentChannel.Sms,
        MessageChannel.WhatsApp => ConsentChannel.WhatsApp,
        MessageChannel.Telegram => ConsentChannel.Telegram,
        _ => null,
    };

    public static MessageChannel? ToMessage(ConsentChannel c) => c switch
    {
        ConsentChannel.Email => MessageChannel.Email,
        ConsentChannel.Sms => MessageChannel.Sms,
        ConsentChannel.WhatsApp => MessageChannel.WhatsApp,
        ConsentChannel.Telegram => MessageChannel.Telegram,
        _ => null,
    };

    public static string Name(MessageChannel c) => c == MessageChannel.WebChat ? "web chat" : SendPolicy.Name(ToConsent(c)!.Value);

    public static bool TryParse(string? text, out MessageChannel channel)
    {
        channel = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().Replace("-", "").Replace("_", "").Replace(" ", "");
        if (t.Equals("chat", StringComparison.OrdinalIgnoreCase) || t.Equals("widget", StringComparison.OrdinalIgnoreCase))
        {
            channel = MessageChannel.WebChat;
            return true;
        }
        return Enum.TryParse(t, true, out channel) && Enum.IsDefined(channel);
    }

    public static MessageStatus FromOutbox(OutboundStatus s) => s switch
    {
        OutboundStatus.Queued => MessageStatus.Queued,
        OutboundStatus.Deferred => MessageStatus.Deferred,
        OutboundStatus.Sent => MessageStatus.Sent,
        OutboundStatus.Blocked => MessageStatus.Blocked,
        _ => MessageStatus.Failed,
    };

    /// Receipts only move a message forward (Sent → Delivered → Read); Failed can come at any point.
    public static bool IsProgress(MessageStatus from, MessageStatus to) => to == MessageStatus.Failed
        ? from is MessageStatus.Queued or MessageStatus.Sent or MessageStatus.Delivered
        : Rank(to) > Rank(from);

    private static int Rank(MessageStatus s) => s switch
    {
        MessageStatus.Queued or MessageStatus.Deferred => 1,
        MessageStatus.Sent => 2,
        MessageStatus.Delivered => 3,
        MessageStatus.Read => 4,
        _ => 0,
    };
}

public static class InboxText
{
    /// One line for the inbox list: the subject for email, else the start of the body.
    public static string Preview(string? subject, string body)
    {
        var text = string.IsNullOrWhiteSpace(subject) ? body : $"{subject.Trim()} — {body}";
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 150 ? line : line[..149] + "…";
    }

    /// "Olivia Grant" → (Olivia, Grant); "omar" → (Omar, ""); nothing → (Unknown, "").
    public static (string First, string Last) SplitName(string? name)
    {
        var parts = (name ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = parts.Length > 0 ? parts[0] : "";
        var last = parts.Length > 1 ? parts[1] : "";
        if (first.Length > 0 && char.IsLower(first[0]) && first.All(char.IsLetter)) first = char.ToUpperInvariant(first[0]) + first[1..];
        if (first.Length == 0) first = "Unknown";
        return (Cut(first, 80), Cut(last, 80));
    }

    public static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    public static string? CutOrNull(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : Cut(s.Trim(), max);

    /// The longest message each channel takes: SMS is kept to about six segments.
    public static int MaxBody(MessageChannel c) => c == MessageChannel.Sms ? 1000 : 4000;
}

/// The Messaging service refused the message (bad number, outside WhatsApp's 24-hour window, ...): Failed.
public sealed class ChannelRefusedException(string message) : Exception(message);

/// The Messaging service could not be reached: the outbox tries again a few times before giving up.
public sealed class ChannelUnavailableException(string message) : Exception(message);
