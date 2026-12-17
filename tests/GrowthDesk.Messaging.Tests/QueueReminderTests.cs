using GrowthDesk.Messaging.Api.Alerts;
using Xunit;

/// Day 15: the approval-queue email repeats every 6 hours, or at once when the queue grew by QueueMaxItems more.
public class QueueReminderTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_first_email_goes_at_once() => Assert.True(AlertRules.QueueReminderDue(null, null, Now, 6, 5));

    [Fact]
    public void An_hour_later_with_the_same_queue_it_waits() =>
        Assert.False(AlertRules.QueueReminderDue(Now.AddHours(-1), 6, Now, 7, 5));

    [Fact]
    public void Six_hours_later_it_reminds() => Assert.True(AlertRules.QueueReminderDue(Now.AddHours(-6), 6, Now, 6, 5));

    [Fact]
    public void A_queue_that_grew_by_max_items_goes_at_once() =>
        Assert.True(AlertRules.QueueReminderDue(Now.AddMinutes(-20), 6, Now, 11, 5));

    [Theory]
    [InlineData("[GrowthDesk] AI approval queue backing up: 7 replies waiting", 7)]
    [InlineData("[GrowthDesk] AI approval queue backing up: 1 reply waiting", 1)]
    [InlineData("[GrowthDesk] 2 new error types", null)]
    public void The_count_is_read_back_from_the_subject(string subject, int? expected) =>
        Assert.Equal(expected, AlertRules.WaitingFromSubject(subject));
}
