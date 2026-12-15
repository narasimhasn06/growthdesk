using GrowthDesk.Messaging.Api.Alerts;

namespace GrowthDesk.Messaging.Tests;

public class AlertRulesTests
{
    [Fact]
    public void Errors_that_differ_only_in_numbers_or_ids_share_a_key()
    {
        var a = AlertRules.ErrorKey("crm", "Lead 41 failed for workspace 7");
        var b = AlertRules.ErrorKey("crm", "Lead 977 failed for workspace 12");
        Assert.Equal(a, b);

        var c = AlertRules.ErrorKey("messaging", "No file 3f2504e0-4f89-11d3-9a0c-0305e82c3301");
        var d = AlertRules.ErrorKey("messaging", "No file 9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d");
        Assert.Equal(c, d);
    }

    [Fact]
    public void Different_services_or_messages_get_different_keys()
    {
        Assert.NotEqual(AlertRules.ErrorKey("crm", "Boom"), AlertRules.ErrorKey("messaging", "Boom"));
        Assert.NotEqual(AlertRules.ErrorKey("crm", "Boom"), AlertRules.ErrorKey("crm", "Crash"));
    }

    [Fact]
    public void Only_the_first_line_and_a_limited_length_count()
    {
        var withTrace = AlertRules.ErrorKey("crm", "Boom\n   at Some.Stack.Trace()");
        Assert.Equal(AlertRules.ErrorKey("crm", "Boom"), withTrace);
        Assert.True(AlertRules.ErrorKey("crm", new string('x', 500)).Length <= "crm:".Length + 120);
    }

    [Fact]
    public void Throttle_blocks_inside_the_window_and_allows_after_it()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(AlertRules.IsThrottled(null, now, 15));
        Assert.True(AlertRules.IsThrottled(now.AddMinutes(-14), now, 15));
        Assert.False(AlertRules.IsThrottled(now.AddMinutes(-15), now, 15));
        Assert.False(AlertRules.IsThrottled(now.AddHours(-3), now, 15));
    }

    [Fact]
    public void Failed_send_2_minutes_ago_does_not_throttle()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var last = AlertRules.LastSent([(now.AddMinutes(-2), "Failed")]);
        Assert.False(AlertRules.IsThrottled(last, now, 15));
    }

    [Fact]
    public void Sent_email_2_minutes_ago_does_throttle()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var last = AlertRules.LastSent([(now.AddMinutes(-2), "Sent")]);
        Assert.True(AlertRules.IsThrottled(last, now, 15));
    }

    [Theory]
    [InlineData(5, 5, false)]
    [InlineData(6, 5, true)]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    public void Queue_alert_needs_more_than_the_limit(int waiting, int max, bool expected) =>
        Assert.Equal(expected, AlertRules.QueueNeedsAlert(waiting, max));

    [Theory]
    [InlineData("admin@example.com", true)]
    [InlineData("  admin@example.com  ", false)]
    [InlineData("no-at-sign", false)]
    [InlineData("Name <a@b.com>", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Email_validation(string? email, bool expected) =>
        Assert.Equal(expected, AlertRules.IsValidEmail(email));

    [Theory]
    [InlineData("HTTP \"GET\" \"/api/crm/test-error\" responded 500 in 1.7 ms", true)]
    [InlineData("An unhandled exception has occurred while executing the request.", false)]
    public void Request_summary_lines_are_recognised(string message, bool expected) =>
        Assert.Equal(expected, AlertRules.IsRequestSummary(message));

    [Theory]
    [InlineData(1, "1 hour")]
    [InlineData(4, "4 hours")]
    public void Hours_read_naturally(int n, string expected) =>
        Assert.Equal(expected, AlertRules.Hours(n));

    // Time of the last alert email that really went out. Failed sends and "No recipients" rows don't count.
    public static DateTime? LastSent(IEnumerable<(DateTime At, string Result)> rows) =>
        rows.Where(r => r.Result == "Sent").Select(r => (DateTime?)r.At).Max();

    [Fact]
    public void The_approval_queue_alerts_when_more_than_the_limit_wait()
    {
        Assert.False(AlertRules.QueueNeedsAlert(5, 5));
        Assert.True(AlertRules.QueueNeedsAlert(6, 5));
    }

    [Fact]
    public void The_approval_queue_alerts_when_the_oldest_draft_has_waited_too_long()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(AlertRules.QueueTooOld(now.AddHours(-23).AddMinutes(-59), now, 24));
        Assert.True(AlertRules.QueueTooOld(now.AddHours(-24), now, 24));
    }
}