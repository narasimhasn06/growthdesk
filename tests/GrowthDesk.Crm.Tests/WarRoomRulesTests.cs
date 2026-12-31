using GrowthDesk.Crm.Api.Bot;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Crm.Api.WarRoom;

namespace GrowthDesk.Crm.Tests;

/// Day 36 rules that need no database: what a pause does to each automation, when a held journey step runs after a resume, and
/// what counts as an incident.
public sealed class WarRoomRulesTests
{
    private static readonly DateTime Now = new(2027, 1, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2027, 1, 4);

    private static DateTime? Next(double dueHoursAgo, int step, double joinedHoursAgo, double pausedHoursAgo, bool birthday = false, int joinedDaysAgo = 0) =>
        PauseRules.NextAtOnResume(Now.AddHours(-dueHoursAgo), step, Now.AddHours(-joinedHoursAgo), Now.AddHours(-pausedHoursAgo), Now, birthday,
            Today.AddDays(-joinedDaysAgo), Today);

    [Fact]
    public void The_clock_of_someone_in_a_journey_stands_still_while_it_is_paused()
    {
        // paused 10 hours ago, the next step was 2 hours away then: it is 2 hours away now
        Assert.Equal(Now.AddHours(2), Next(8, 1, 48, 10));
        // paused for a week in the middle of the journey: still 2 hours away, not lost
        Assert.Equal(Now.AddHours(2), Next(7 * 24 - 2, 2, 400, 7 * 24));
        // not due for days: moves by the length of the pause
        Assert.Equal(Now.AddHours(30), Next(-20, 1, 48, 10));
    }

    [Fact]
    public void A_lead_who_came_during_the_pause_is_written_to_at_once_unless_it_is_over_a_day_late()
    {
        Assert.Equal(Now.AddHours(-3), Next(3, 0, 3, 10));      // due: the next pass sends it
        Assert.Equal(Now.AddHours(1), Next(-1, 0, 3, 10));      // its own waiting time isn't lengthened
        Assert.Equal(Now.AddHours(-24), Next(24, 0, 24, 48));   // a day exactly is still fine
        Assert.Null(Next(24.1, 0, 24.1, 48));
        Assert.Null(Next(25, 0, 30, 26));                       // joined before it, but nothing was sent yet
    }

    [Fact]
    public void A_birthday_that_is_over_is_not_greeted()
    {
        Assert.NotNull(Next(5, 0, 5, 5, birthday: true));
        Assert.Null(Next(5, 0, 5, 5, birthday: true, joinedDaysAgo: 1));
    }

    [Fact]
    public void A_paused_automation_does_nothing_and_a_paused_bot_does_not_hand_its_threads_to_the_texter()
    {
        var ws = new Workspace { Name = "W", BotEnabled = true, TexterEnabled = true, MissedCallEnabled = true };
        Assert.True(BotScript.Runs(ws, MessageChannel.Telegram) && TexterRules.Runs(ws, MessageChannel.Sms));
        Assert.Contains("send you a text", CallRules.Say(ws));
        ws.Paused = [PauseRules.Bot, PauseRules.Texter, PauseRules.TextBack];
        Assert.False(BotScript.Runs(ws, MessageChannel.Telegram) || TexterRules.Runs(ws, MessageChannel.Sms));
        Assert.True(BotScript.IsOn(ws, MessageChannel.Telegram));        // still the bot's thread
        Assert.False(BotScript.IsOn(ws, MessageChannel.Email));
        Assert.DoesNotContain("text message", CallRules.Say(ws));        // no promise that nobody keeps
    }

    [Fact]
    public void Every_automation_says_what_a_pause_and_a_resume_do()
    {
        Assert.Equal(PauseRules.Fixed.Count, PauseRules.Fixed.Select(a => a.Key).Distinct().Count());
        Assert.All(PauseRules.Fixed, a => Assert.True(a.WhilePaused.Length > 5 && a.OnResume.Length > 5 && a.Page.StartsWith('/')));
        Assert.Equal([PauseRules.Store, PauseRules.Payments], PauseRules.Fixed.Where(a => a.Kind == PauseKind.Kept).Select(a => a.Key));
        var j = new Journey { Name = "Speed-to-lead" };
        var info = PauseRules.ForJourney(j);
        Assert.Equal((j.Id, PauseKind.Held, "Journey: Speed-to-lead"), (PauseRules.JourneyId(info.Key), info.Kind, info.Name));
        Assert.Null(PauseRules.JourneyId("journey:nonsense"));
        Assert.Null(PauseRules.JourneyId("store"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("  x ", false)]
    [InlineData("Wrong price in the text", true)]
    public void A_pause_needs_a_reason(string? reason, bool ok) => Assert.Equal(ok, PauseRules.CheckReason(reason) is null);

    private static Found Refused(double minutesAgo) =>
        new(IncidentRules.Messages, "t", FailureKinds.Message, Guid.NewGuid().ToString(), Now.AddMinutes(-minutesAgo), "Sms: refused");

    [Fact]
    public void One_refused_message_is_no_incident_and_three_in_an_hour_are()
    {
        var none = new HashSet<string>();
        Assert.Empty(IncidentRules.Relevant([Refused(5), Refused(10)], none, Now));
        Assert.Empty(IncidentRules.Relevant([Refused(5), Refused(10), Refused(70)], none, Now));
        Assert.Equal(3, IncidentRules.Relevant([Refused(5), Refused(10), Refused(50)], none, Now).Count);
        Assert.Single(IncidentRules.Relevant([Refused(5)], new HashSet<string> { IncidentRules.Messages }, Now));   // it is open already
        var dead = new Found(PauseRules.Store, "t", FailureKinds.Delivery, "1", Now, "orders/create 1");
        Assert.Equal([dead], IncidentRules.Relevant([dead, Refused(5)], none, Now));
    }

    [Fact]
    public void The_alert_names_the_problem_and_the_page_and_nothing_else()
    {
        var i = new Incident { Title = IncidentRules.TitleOf(PauseRules.Store), Failures = 4 };
        var (text, subject, body) = IncidentRules.Alert("Northpaw Treats", i, "https://app.test");
        Assert.Contains("Northpaw Treats: Store webhooks failed for good (4 failures so far)", text);
        Assert.Contains($"https://app.test/war-room?incident={i.Id}", text);
        Assert.Contains($"https://app.test/war-room?incident={i.Id}", body);
        Assert.True(text.Length < 900 && subject.Length < 120);
    }
}
