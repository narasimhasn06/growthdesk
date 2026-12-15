using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Inbox;

namespace GrowthDesk.Crm.Tests;

/// Day 6 inbox rules that need no database: the reply window, channel mapping, previews, names and addresses.
public sealed class InboxRulesTests
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private static readonly DateTime Night = new(2026, 12, 15, 23, 0, 0, DateTimeKind.Utc);   // 23:00 in London
    private static readonly DateTime Day = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    private static SendDecision Decide(ConsentStatus? consent, DateTime now, DateTime? lastIn) =>
        SendPolicy.Decide(ConsentChannel.Sms, consent, true, London, 8, 20, now, lastIn);

    [Fact]
    public void A_reply_within_24_hours_needs_no_consent_record()
    {
        var d = Decide(null, Day, Day.AddHours(-3));
        Assert.Equal(SendVerdict.Allowed, d.Verdict);
        Assert.Contains("Replying to their SMS message from 3 hours ago", d.Reason);
    }

    [Fact]
    public void Without_a_recent_message_no_consent_still_blocks()
    {
        Assert.Equal(SendVerdict.Blocked, Decide(null, Day, null).Verdict);
        Assert.Equal(SendVerdict.Blocked, Decide(null, Day, Day.AddHours(-25)).Verdict);
    }

    [Fact]
    public void An_opt_out_blocks_even_a_reply_to_a_fresh_message()
    {
        var d = Decide(ConsentStatus.Withdrawn, Day, Day.AddMinutes(-2));
        Assert.Equal(SendVerdict.Blocked, d.Verdict);
        Assert.Contains("withdrawn", d.Reason);
    }

    [Fact]
    public void Someone_who_wrote_in_the_last_30_minutes_gets_a_reply_at_night()
    {
        var d = Decide(null, Night, Night.AddMinutes(-10));
        Assert.Equal(SendVerdict.Allowed, d.Verdict);
        Assert.Contains("texting hours don't apply", d.Reason);
    }

    [Fact]
    public void An_older_message_still_waits_for_texting_hours()
    {
        var d = Decide(ConsentStatus.Granted, Night, Night.AddHours(-2));
        Assert.Equal(SendVerdict.Deferred, d.Verdict);
        Assert.NotNull(d.NotBeforeUtc);
    }

    [Fact]
    public void Day5_decisions_are_unchanged_without_a_last_message()
    {
        Assert.Equal("Consent on record; email has no quiet hours.",
            SendPolicy.Decide(ConsentChannel.Email, ConsentStatus.Granted, true, London, 8, 20, Night).Reason);
        Assert.Equal(SendVerdict.Deferred, Decide(ConsentStatus.Granted, Night, null).Verdict);
    }

    [Theory]
    [InlineData("whatsapp", MessageChannel.WhatsApp)]
    [InlineData("SMS", MessageChannel.Sms)]
    [InlineData("web-chat", MessageChannel.WebChat)]
    [InlineData("chat", MessageChannel.WebChat)]
    [InlineData("Email", MessageChannel.Email)]
    public void Channel_names_parse(string text, MessageChannel expected)
    {
        Assert.True(ChannelMap.TryParse(text, out var ch));
        Assert.Equal(expected, ch);
    }

    [Fact]
    public void Channels_map_to_consent_and_back()
    {
        foreach (var ch in new[] { MessageChannel.Email, MessageChannel.Sms, MessageChannel.WhatsApp, MessageChannel.Telegram })
            Assert.Equal(ch, ChannelMap.ToMessage(ChannelMap.ToConsent(ch)!.Value));
        Assert.Null(ChannelMap.ToConsent(MessageChannel.WebChat));
        Assert.Null(ChannelMap.ToMessage(ConsentChannel.Call));
        Assert.False(ChannelMap.TryParse("fax", out _));
    }

    [Fact]
    public void Receipts_only_move_forward()
    {
        Assert.True(ChannelMap.IsProgress(MessageStatus.Sent, MessageStatus.Delivered));
        Assert.True(ChannelMap.IsProgress(MessageStatus.Delivered, MessageStatus.Read));
        Assert.False(ChannelMap.IsProgress(MessageStatus.Read, MessageStatus.Delivered));
        Assert.True(ChannelMap.IsProgress(MessageStatus.Sent, MessageStatus.Failed));
        Assert.False(ChannelMap.IsProgress(MessageStatus.Read, MessageStatus.Failed));
    }

    [Fact]
    public void Previews_are_one_short_line()
    {
        Assert.Equal("Hello there friend", InboxText.Preview(null, "Hello\n\nthere   friend"));
        Assert.Equal("Viewing — Saturday?", InboxText.Preview("Viewing", "Saturday?"));
        var long1 = InboxText.Preview(null, new string('a', 400));
        Assert.Equal(150, long1.Length);
        Assert.EndsWith("…", long1);
    }

    [Theory]
    [InlineData("Olivia Grant", "Olivia", "Grant")]
    [InlineData("omar", "Omar", "")]
    [InlineData("  ", "Unknown", "")]
    [InlineData(null, "Unknown", "")]
    [InlineData("Mary Jane Watson", "Mary", "Jane Watson")]
    public void Names_split_for_new_contacts(string? name, string first, string last) =>
        Assert.Equal((first, last), InboxText.SplitName(name));

    [Theory]
    [InlineData(MessageChannel.Email, "Hello@Example.com", "hello@example.com")]
    [InlineData(MessageChannel.Sms, "07700 900999", "+447700900999")]
    [InlineData(MessageChannel.WhatsApp, "123456789012345", "123456789012345")]
    [InlineData(MessageChannel.WhatsApp, "+44 7700", null)]
    [InlineData(MessageChannel.Telegram, "BOT", "bot")]
    [InlineData(MessageChannel.Telegram, "123", null)]
    [InlineData(MessageChannel.WebChat, "wk_0123456789abcdef0123", "wk_0123456789abcdef0123")]
    [InlineData(MessageChannel.WebChat, "secret", null)]
    public void Channel_addresses_are_checked(MessageChannel ch, string raw, string? expected) =>
        Assert.Equal(expected, InboxEndpoints.NormalizeAddress(ch, raw, "GB"));

    [Fact]
    public void New_widget_keys_are_valid_and_different()
    {
        var a = InboxEndpoints.NewWidgetKey();
        Assert.Equal(a, InboxEndpoints.NormalizeAddress(MessageChannel.WebChat, a, "GB"));
        Assert.NotEqual(a, InboxEndpoints.NewWidgetKey());
        Assert.StartsWith("wk_", InboxEndpoints.NormalizeAddress(MessageChannel.WebChat, "new", "GB"));
    }
}
