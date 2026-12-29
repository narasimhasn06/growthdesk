using System.Text;
using System.Text.Json;
using GrowthDesk.Messaging.Api.Channels;
using MimeKit;

namespace GrowthDesk.Messaging.Tests;

/// Day 6: webhook signatures and payloads for each provider, email clean-up and the live-send switch. No network.
public sealed class ChannelParsingTests
{
    // ---- signatures ----

    [Fact]
    public void Twilio_signature_matches_its_documented_example()
    {
        // Twilio's documented method (URL + fields sorted by name, HMAC-SHA1 with the auth token), worked out independently.
        var form = new Dictionary<string, string>
        {
            ["CallSid"] = "CA1234567890ABCDE", ["Caller"] = "+12349013030", ["Digits"] = "1234",
            ["From"] = "+12349013030", ["To"] = "+18005551212",
        };
        const string url = "https://example.com/myapp.php?foo=1&bar=2";
        Assert.Equal("vNe7KK2kJwCsxc9K3OLkkKB3qqI=", TwilioSignature.Compute("12345", url, form));
        Assert.True(TwilioSignature.IsValid("12345", url, form, "vNe7KK2kJwCsxc9K3OLkkKB3qqI="));
        Assert.False(TwilioSignature.IsValid("12345", url + "&x=1", form, "vNe7KK2kJwCsxc9K3OLkkKB3qqI="));
        Assert.False(TwilioSignature.IsValid("", url, form, "vNe7KK2kJwCsxc9K3OLkkKB3qqI="));
    }

    [Fact]
    public void Meta_signature_is_checked_against_the_raw_body()
    {
        var body = Encoding.UTF8.GetBytes("{\"object\":\"whatsapp_business_account\"}");
        var signature = MetaSignature.Compute("app-secret", body);
        Assert.StartsWith("sha256=", signature);
        Assert.True(MetaSignature.IsValid("app-secret", body, signature));
        Assert.True(MetaSignature.IsValid("app-secret", body, signature.ToUpperInvariant().Replace("SHA256=", "sha256=")));
        Assert.False(MetaSignature.IsValid("other-secret", body, signature));
        Assert.False(MetaSignature.IsValid("app-secret", [.. body, 32], signature));
        Assert.False(MetaSignature.IsValid("app-secret", body, null));
    }

    // ---- WhatsApp ----

    private const string WhatsAppSample = """
    {"object":"whatsapp_business_account","entry":[{"id":"WABA","changes":[{"field":"messages","value":{
      "messaging_product":"whatsapp","metadata":{"display_phone_number":"15550001111","phone_number_id":"123456789012345"},
      "contacts":[{"profile":{"name":"Omar Al-Farsi"},"wa_id":"447700900201"}],
      "messages":[
        {"from":"447700900201","id":"wamid.A","timestamp":"1765800000","type":"text","text":{"body":"هل يوجد مكان؟"}},
        {"from":"447700900201","id":"wamid.B","timestamp":"1765800060","type":"image","image":{"caption":"The kit list"}},
        {"from":"447700900201","id":"wamid.C","timestamp":"1765800090","type":"reaction","reaction":{"emoji":"👍"}},
        {"from":"447700900201","id":"wamid.D","timestamp":"1765800120","type":"interactive","interactive":{"type":"button_reply","button_reply":{"id":"yes","title":"Yes please"}}}
      ],
      "statuses":[{"id":"wamid.OUT1","status":"read","timestamp":"1765800200","recipient_id":"447700900201"},
                  {"id":"wamid.OUT2","status":"failed","timestamp":"1765800200","errors":[{"code":131047,"title":"Re-engagement message","message":"Re-engagement message"}]}]
    }}]}]}
    """;

    [Fact]
    public void WhatsApp_messages_are_read_with_the_business_number_and_the_sender_name()
    {
        var (messages, _) = WhatsAppPayload.Parse(JsonDocument.Parse(WhatsAppSample).RootElement);
        Assert.Equal(3, messages.Count);                                  // the reaction isn't a message
        var first = messages[0];
        Assert.Equal("WhatsApp", first.Channel);
        Assert.Equal("123456789012345", first.Account);
        Assert.Equal("+447700900201", first.From);
        Assert.Equal("Omar Al-Farsi", first.FromName);
        Assert.Equal("هل يوجد مكان؟", first.Body);
        Assert.Equal("wamid.A", first.ExternalId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765800000).UtcDateTime, first.At);
        Assert.Equal("[photo] The kit list", messages[1].Body);
        Assert.Equal("Yes please", messages[2].Body);
    }

    [Fact]
    public void WhatsApp_statuses_become_receipts()
    {
        var (_, receipts) = WhatsAppPayload.Parse(JsonDocument.Parse(WhatsAppSample).RootElement);
        Assert.Equal(2, receipts.Count);
        Assert.Equal(("wamid.OUT1", "Read"), (receipts[0].ExternalId, receipts[0].Status));
        Assert.Equal("Failed", receipts[1].Status);
        Assert.Contains("Re-engagement", receipts[1].Detail);
    }

    [Fact]
    public void Meta_errors_are_explained()
    {
        var json = JsonDocument.Parse("""{"error":{"message":"(#131047) Re-engagement message","code":131047}}""").RootElement;
        Assert.Contains("24 hours", ChannelDispatcher.MetaError(json, 400));
        var other = JsonDocument.Parse("""{"error":{"message":"Something else","code":100}}""").RootElement;
        Assert.Equal("WhatsApp 100: Something else", ChannelDispatcher.MetaError(other, 400));
    }

    // ---- Twilio ----

    [Fact]
    public void A_twilio_sms_and_its_status_callback_are_read()
    {
        var sms = TwilioPayload.ParseSms(new Dictionary<string, string>
        {
            ["MessageSid"] = "SM123", ["From"] = "+447700900101", ["To"] = "+447700900999", ["Body"] = "STOP", ["NumMedia"] = "0",
        });
        Assert.NotNull(sms);
        Assert.Equal(("Sms", "+447700900999", "+447700900101", "STOP", "SM123"), (sms.Channel, sms.Account, sms.From, sms.Body, sms.ExternalId));

        var photo = TwilioPayload.ParseSms(new Dictionary<string, string> { ["From"] = "+1", ["To"] = "+2", ["Body"] = "", ["NumMedia"] = "2" });
        Assert.Equal("[2 attachments]", photo!.Body);

        var status = TwilioPayload.ParseStatus(new Dictionary<string, string> { ["MessageSid"] = "SM9", ["MessageStatus"] = "undelivered", ["ErrorCode"] = "30003" });
        Assert.Equal(("SM9", "Failed", "Twilio error 30003"), (status!.ExternalId, status.Status, status.Detail));
        Assert.Null(TwilioPayload.ParseStatus(new Dictionary<string, string> { ["MessageSid"] = "SM9", ["MessageStatus"] = "queued" }));
    }

    // ---- Telegram ----

    [Fact]
    public void A_private_telegram_message_is_read_and_a_shared_phone_links_the_contact()
    {
        var text = TelegramPayload.Parse(JsonDocument.Parse("""
            {"update_id":1,"message":{"message_id":7,"date":1765800000,"chat":{"id":555,"type":"private"},
             "from":{"id":555,"first_name":"Layla","last_name":"Haddad"},"text":"Hello!"}}
            """).RootElement);
        Assert.Equal(("Telegram", "bot", "555", "Layla Haddad", "Hello!", "555:7"),
            (text!.Channel, text.Account, text.From, text.FromName, text.Body, text.ExternalId));

        var shared = TelegramPayload.Parse(JsonDocument.Parse("""
            {"update_id":2,"message":{"message_id":8,"date":1765800000,"chat":{"id":555,"type":"private"},"from":{"id":555,"first_name":"Layla"},
             "contact":{"phone_number":"447700900202","first_name":"Layla","user_id":555}}}
            """).RootElement);
        Assert.Equal("+447700900202", shared!.SharedPhone);
        Assert.Equal("[shared their phone number]", shared.Body);

        Assert.Null(TelegramPayload.Parse(JsonDocument.Parse("""
            {"update_id":3,"message":{"message_id":9,"chat":{"id":-100,"type":"group"},"from":{"id":1},"text":"hi all"}}
            """).RootElement));
        Assert.Null(TelegramPayload.Parse(JsonDocument.Parse("""{"update_id":4,"edited_message":{"message_id":7}}""").RootElement));
    }

    // Day 32
    [Fact]
    public void Only_a_voice_note_from_the_teams_own_chat_is_one_for_the_assistant()
    {
        var voice = JsonDocument.Parse("""
            {"update_id":5,"message":{"message_id":12,"date":1798500000,"chat":{"id":777,"type":"private"},"from":{"id":777,"first_name":"Ava"},
             "voice":{"file_id":"AwACAgUAAx","duration":7,"mime_type":"audio/ogg","file_size":28000}}}
            """).RootElement;
        var note = TelegramPayload.TeamVoiceNote(voice, " 777 ");
        Assert.Equal(("777:12", "AwACAgUAAx", "audio/ogg", 7, "Ava"), (note!.ExternalId, note.FileId, note.MimeType, note.Seconds, note.By));
        Assert.Equal(new DateTime(2026, 12, 28, 23, 20, 0, DateTimeKind.Utc), note.At);
        Assert.Null(TelegramPayload.TeamVoiceNote(voice, "555"));   // a customer's: it goes to the inbox
        Assert.Null(TelegramPayload.TeamVoiceNote(voice, ""));
        Assert.Equal("[voice note]", TelegramPayload.Parse(voice)!.Body);
        Assert.Null(TelegramPayload.TeamVoiceNote(JsonDocument.Parse("""{"message":{"message_id":13,"chat":{"id":777,"type":"private"},"text":"hi"}}""").RootElement, "777"));
    }

    // ---- email ----

    [Fact]
    public void Email_keeps_only_the_new_text()
    {
        const string reply = "Thursday works for us.\n\nThanks,\nAisha\n\nOn Mon, 14 Dec 2026 at 10:02, Harbourline <harbourline@growthdesk.local> wrote:\n> When suits you?\n";
        Assert.Equal("Thursday works for us.\n\nThanks,\nAisha", EmailText.NewText(reply));
        Assert.Equal("Yes please", EmailText.NewText("Yes please\r\n-----Original Message-----\r\nFrom: someone"));
        Assert.Equal("Hello\nworld & co", EmailText.FromHtml("<p>Hello</p><div>world &amp; co</div><script>x()</script>").Trim());
    }

    [Fact]
    public void Imap_skips_auto_replies_and_our_own_mail()
    {
        var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress("Aisha Rahman", "Aisha.Rahman@example.org"));
        mail.To.Add(MailboxAddress.Parse("harbourline@growthdesk.local"));
        mail.Subject = "Valuation";
        mail.MessageId = "abc@example.org";
        mail.Body = new TextPart("plain") { Text = "Is Thursday OK?" };
        var inbound = ImapPoller.ToInbound(mail, "harbourline@growthdesk.local");
        Assert.Equal(("Email", "harbourline@growthdesk.local", "aisha.rahman@example.org", "Aisha Rahman", "Valuation", "Is Thursday OK?", "abc@example.org"),
            (inbound!.Channel, inbound.Account, inbound.From, inbound.FromName, inbound.Subject, inbound.Body, inbound.ExternalId));

        mail.Headers.Add("Auto-Submitted", "auto-replied");
        Assert.Null(ImapPoller.ToInbound(mail, "harbourline@growthdesk.local"));
        var own = new MimeMessage();
        own.From.Add(MailboxAddress.Parse("harbourline@growthdesk.local"));
        own.Body = new TextPart("plain") { Text = "copy" };
        Assert.Null(ImapPoller.ToInbound(own, "harbourline@growthdesk.local"));
    }

    // ---- live sending ----

    [Fact]
    public void Test_recipients_match_however_the_number_is_written()
    {
        var o = new ChannelsOptions { TestRecipients = "+44 7700 900101, Me@Example.com" };
        Assert.True(o.IsTestRecipient("+447700900101"));
        Assert.True(o.IsTestRecipient("447700900101"));
        Assert.True(o.IsTestRecipient("me@example.com"));
        Assert.False(o.IsTestRecipient("+447700900102"));
        Assert.False(new ChannelsOptions().IsTestRecipient("+447700900101"));
    }

    [Fact]
    public void Addresses_are_masked_in_logs()
    {
        Assert.Equal("+44…101", ChannelDispatcher.Mask("+447700900101"));
        Assert.Equal("o***@example.com", ChannelDispatcher.Mask("olivia@example.com"));
    }
}
