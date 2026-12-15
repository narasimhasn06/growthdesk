using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;

namespace GrowthDesk.Crm.Tests;

/// Day 7: the rule behind the inbox's urgency filter. No database.
public sealed class InboxUrgencyTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    private static (InboxUrgency U, string Why) Of(MessageDirection last, int minutesAgo, Temperature? hot = null,
        bool optedOut = false, ConversationStatus status = ConversationStatus.Open) =>
        UrgencyRules.Of(status, last, Now.AddMinutes(-minutesAgo), hot, optedOut, Now);

    [Fact]
    public void A_fresh_message_waiting_for_a_reply_is_normal()
    {
        var (u, why) = Of(MessageDirection.In, 5);
        Assert.Equal(InboxUrgency.Normal, u);
        Assert.Equal("Waiting 5 min for a reply", why);
    }

    [Fact]
    public void Waiting_an_hour_or_more_is_high()
    {
        Assert.Equal(InboxUrgency.High, Of(MessageDirection.In, 60).U);
        Assert.Equal("Waiting 3 h for a reply", Of(MessageDirection.In, 180).Why);
    }

    [Fact]
    public void A_hot_lead_waiting_is_high_at_once()
    {
        var (u, why) = Of(MessageDirection.In, 2, Temperature.Hot);
        Assert.Equal(InboxUrgency.High, u);
        Assert.Equal("Hot lead waiting 2 min", why);
        Assert.Equal(InboxUrgency.Normal, Of(MessageDirection.In, 2, Temperature.Warm).U);
    }

    [Fact]
    public void Answered_closed_or_opted_out_threads_are_low()
    {
        Assert.Equal((InboxUrgency.Low, "Answered"), Of(MessageDirection.Out, 600, Temperature.Hot));
        Assert.Equal((InboxUrgency.Low, "Closed"), Of(MessageDirection.In, 600, status: ConversationStatus.Closed));
        Assert.Equal(InboxUrgency.Low, Of(MessageDirection.In, 600, Temperature.Hot, optedOut: true).U);
    }

    [Theory]
    [InlineData(0, "0 min")]
    [InlineData(59, "59 min")]
    [InlineData(60, "1 h")]
    [InlineData(47 * 60, "47 h")]
    [InlineData(72 * 60, "3 days")]
    [InlineData(-5, "0 min")]
    public void Waits_read_naturally(int minutes, string expected) =>
        Assert.Equal(expected, UrgencyRules.Wait(TimeSpan.FromMinutes(minutes)));
}
