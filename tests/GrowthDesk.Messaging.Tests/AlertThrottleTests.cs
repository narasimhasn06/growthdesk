using GrowthDesk.Messaging.Api.Alerts;
using Xunit;

public class AlertThrottleTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private const int ThrottleMinutes = 15;

    [Fact]
    public void Failed_send_2_minutes_ago_does_not_throttle()
    {
        var last = AlertRules.LastSent([(Now.AddMinutes(-2), "Failed")]);
        Assert.False(AlertRules.IsThrottled(last, Now, ThrottleMinutes));
    }

    [Fact]
    public void Sent_email_2_minutes_ago_does_throttle()
    {
        var last = AlertRules.LastSent([(Now.AddMinutes(-2), "Sent")]);
        Assert.True(AlertRules.IsThrottled(last, Now, ThrottleMinutes));
    }
}