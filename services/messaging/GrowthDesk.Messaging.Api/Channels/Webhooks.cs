using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GrowthDesk.Messaging.Api.Channels;

/// Twilio signs each webhook: Base64(HMAC-SHA1(auth token, full URL + every form field name and value, sorted by name)).
/// https://www.twilio.com/docs/usage/security#validating-requests
public static class TwilioSignature
{
    public const string Header = "X-Twilio-Signature";

    public static string Compute(string authToken, string url, IEnumerable<KeyValuePair<string, string>> form)
    {
        var sb = new StringBuilder(url);
        foreach (var (key, value) in form.OrderBy(p => p.Key, StringComparer.Ordinal)) sb.Append(key).Append(value);
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(authToken));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public static bool IsValid(string authToken, string url, IEnumerable<KeyValuePair<string, string>> form, string? signature) =>
        !string.IsNullOrEmpty(authToken) && !string.IsNullOrEmpty(signature)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Compute(authToken, url, form)), Encoding.UTF8.GetBytes(signature));
}

/// Meta signs each webhook body: X-Hub-Signature-256 = "sha256=" + hex(HMAC-SHA256(app secret, raw body)).
public static class MetaSignature
{
    public const string Header = "X-Hub-Signature-256";

    public static string Compute(string appSecret, byte[] body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body));

    public static bool IsValid(string appSecret, byte[] body, string? signature) =>
        !string.IsNullOrEmpty(appSecret) && !string.IsNullOrEmpty(signature)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Compute(appSecret, body)),
            Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant()));
}

/// The Meta Cloud API webhook ("messages" field): messages people sent to a business number, and receipts for ours.
/// https://developers.facebook.com/docs/whatsapp/cloud-api/webhooks/components
public static class WhatsAppPayload
{
    public static (List<Inbound> Messages, List<Receipt> Receipts) Parse(JsonElement root)
    {
        var messages = new List<Inbound>();
        var receipts = new List<Receipt>();
        foreach (var entry in Array(root, "entry"))
        foreach (var change in Array(entry, "changes"))
        {
            if (Str(change, "field") != "messages" || !change.TryGetProperty("value", out var value)) continue;
            var account = value.TryGetProperty("metadata", out var meta) ? Str(meta, "phone_number_id") ?? "" : "";
            var names = Array(value, "contacts")
                .Select(c => (Id: Str(c, "wa_id"), Name: c.TryGetProperty("profile", out var p) ? Str(p, "name") : null))
                .Where(c => c.Id is not null).GroupBy(c => c.Id!).ToDictionary(g => g.Key, g => g.First().Name);

            foreach (var m in Array(value, "messages"))
            {
                var from = Str(m, "from");
                var body = Body(m);
                if (from is null || body is null) continue;            // reactions and system notices aren't messages
                names.TryGetValue(from, out var name);
                messages.Add(new Inbound("WhatsApp", account, "+" + from, name, null, body, Str(m, "id"), Unix(Str(m, "timestamp"))));
            }
            foreach (var s in Array(value, "statuses"))
            {
                var id = Str(s, "id");
                var status = Str(s, "status") switch
                {
                    "sent" => "Sent",
                    "delivered" => "Delivered",
                    "read" => "Read",
                    "failed" => "Failed",
                    _ => null,
                };
                if (id is null || status is null) continue;
                var error = Array(s, "errors").Select(e => Str(e, "message") ?? Str(e, "title")).FirstOrDefault();
                receipts.Add(new Receipt("WhatsApp", id, status, error is null ? null : "WhatsApp: " + error));
            }
        }
        return (messages, receipts);
    }

    /// The text of a message, or a short note for media ("[photo] caption").
    private static string? Body(JsonElement m)
    {
        var type = Str(m, "type");
        string? Inner(string obj, string prop) => m.TryGetProperty(obj, out var o) ? Str(o, prop) : null;
        return type switch
        {
            "text" => Inner("text", "body"),
            "button" => Inner("button", "text"),
            "interactive" => m.TryGetProperty("interactive", out var i)
                ? (i.TryGetProperty("button_reply", out var b) ? Str(b, "title") : i.TryGetProperty("list_reply", out var l) ? Str(l, "title") : null)
                : null,
            "image" => Join("[photo]", Inner("image", "caption")),
            "video" => Join("[video]", Inner("video", "caption")),
            "document" => Join("[document]", Inner("document", "filename")),
            "audio" => "[voice note]",
            "sticker" => "[sticker]",
            "location" => Join("[location]", Inner("location", "name") ?? Inner("location", "address")),
            "contacts" => "[shared a contact]",
            "reaction" or "system" or null => null,
            _ => $"[{type} message]",
        };
    }

    private static string Join(string note, string? text) => string.IsNullOrWhiteSpace(text) ? note : $"{note} {text}";

    internal static IEnumerable<JsonElement> Array(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray() : [];

    internal static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    internal static DateTime? Unix(string? seconds) =>
        long.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && s > 0
            ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime : null;
}

/// Twilio's form posts: an incoming SMS, and the status callback for one we sent.
public static class TwilioPayload
{
    public static Inbound? ParseSms(IReadOnlyDictionary<string, string> f)
    {
        if (!f.TryGetValue("From", out var from) || !f.TryGetValue("To", out var to)) return null;
        var body = f.GetValueOrDefault("Body")?.Trim() ?? "";
        if (int.TryParse(f.GetValueOrDefault("NumMedia"), out var media) && media > 0)
            body = (body + $" [{media} attachment{(media == 1 ? "" : "s")}]").Trim();
        if (body.Length == 0) return null;
        return new Inbound("Sms", to, from, f.GetValueOrDefault("ProfileName"), null, body, f.GetValueOrDefault("MessageSid"), null);
    }

    public static Receipt? ParseStatus(IReadOnlyDictionary<string, string> f)
    {
        if (!f.TryGetValue("MessageSid", out var sid)) return null;
        var status = f.GetValueOrDefault("MessageStatus") switch
        {
            "sent" => "Sent",
            "delivered" => "Delivered",
            "read" => "Read",
            "undelivered" or "failed" => "Failed",
            _ => null,
        };
        if (status is null) return null;
        var code = f.GetValueOrDefault("ErrorCode");
        return new Receipt("Sms", sid, status, string.IsNullOrEmpty(code) ? null : $"Twilio error {code}");
    }
}

/// A Telegram Bot API update. Only new private messages are filed; edits, channel posts and group chatter aren't.
public static class TelegramPayload
{
    /// Day 32: a voice note in the team's chat (Telegram:AlertChatId); null for anyone else's, which stays a customer's message.
    public static TeamVoice? TeamVoiceNote(JsonElement update, string teamChatId)
    {
        teamChatId = teamChatId.Trim();
        if (teamChatId.Length == 0 || !update.TryGetProperty("message", out var m) || !m.TryGetProperty("chat", out var chat)
            || WhatsAppPayload.Str(chat, "id") != teamChatId || !m.TryGetProperty("voice", out var voice)
            || WhatsAppPayload.Str(voice, "file_id") is not { Length: > 0 } file || WhatsAppPayload.Str(m, "message_id") is not { } id) return null;
        m.TryGetProperty("from", out var from);
        return new TeamVoice($"{teamChatId}:{id}", file, WhatsAppPayload.Str(voice, "mime_type"),
            int.TryParse(WhatsAppPayload.Str(voice, "duration"), out var s) ? s : 0, WhatsAppPayload.Str(from, "first_name"),
            WhatsAppPayload.Unix(WhatsAppPayload.Str(m, "date")));
    }

    public static Inbound? Parse(JsonElement update)
    {
        if (!update.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object) return null;
        if (!m.TryGetProperty("chat", out var chat) || WhatsAppPayload.Str(chat, "type") is { } type && type != "private") return null;
        var chatId = WhatsAppPayload.Str(chat, "id");
        if (chatId is null) return null;
        m.TryGetProperty("from", out var from);
        var name = string.Join(' ', new[] { WhatsAppPayload.Str(from, "first_name"), WhatsAppPayload.Str(from, "last_name") }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        string? sharedPhone = null;
        if (m.TryGetProperty("contact", out var contact)
            && WhatsAppPayload.Str(contact, "user_id") is { } uid && uid == WhatsAppPayload.Str(from, "id")
            && WhatsAppPayload.Str(contact, "phone_number") is { } phone)
            sharedPhone = "+" + new string(phone.Where(char.IsAsciiDigit).ToArray());   // their own number only

        var caption = WhatsAppPayload.Str(m, "caption");
        var body = WhatsAppPayload.Str(m, "text")
            ?? (caption is not null ? "[photo] " + caption : null)
            ?? (sharedPhone is not null ? "[shared their phone number]" : null)
            ?? (m.TryGetProperty("photo", out _) ? "[photo]" : null)
            ?? (m.TryGetProperty("voice", out _) ? "[voice note]" : null)
            ?? (m.TryGetProperty("document", out _) ? "[document]" : null)
            ?? (m.TryGetProperty("sticker", out _) ? "[sticker]" : null);
        if (body is null) return null;
        var messageId = WhatsAppPayload.Str(m, "message_id");
        return new Inbound("Telegram", "bot", chatId, name.Length == 0 ? null : name, null, body,
            messageId is null ? null : $"{chatId}:{messageId}", WhatsAppPayload.Unix(WhatsAppPayload.Str(m, "date")), sharedPhone);
    }
}

/// Email bodies as people write them: the new text only, without the quoted thread or the signature.
public static partial class EmailText
{
    [GeneratedRegex(@"^\s*On .{3,300}wrote:\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WroteLine();

    [GeneratedRegex(@"^\s*(-{2,}\s*Original Message\s*-{2,}|_{10,}|From:\s.+|Sent from my \w+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex CutLine();

    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptBlocks();

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>|</li>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    public static string NewText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var kept = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (WroteLine().IsMatch(line) || CutLine().IsMatch(line) || line == "--") break;
            if (line.StartsWith('>')) continue;
            kept.Add(line);
        }
        var result = string.Join('\n', kept).Trim();
        while (result.Contains("\n\n\n", StringComparison.Ordinal)) result = result.Replace("\n\n\n", "\n\n");
        return result.Length <= 4000 ? result : result[..3999] + "…";
    }

    public static string FromHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var text = ScriptBlocks().Replace(html, "");
        text = LineBreaks().Replace(text, "\n");
        text = Tags().Replace(text, "");
        return WebUtility.HtmlDecode(text);
    }
}
