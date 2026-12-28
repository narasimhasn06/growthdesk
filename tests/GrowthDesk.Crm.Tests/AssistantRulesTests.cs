using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Scoring;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Tests;

/// Day 31, without a database: what the briefing and the reminder say, and when.
public sealed class AssistantRulesTests
{
    private const string App = "https://app.test";
    private static readonly Workspace London = new() { Slug = "harbourline", Name = "Harbourline Estates", TimeZone = "Europe/London", RemindersEnabled = true };

    private static readonly BriefingFacts Empty = new("Harbourline Estates", "Property", new DateOnly(2026, 12, 28), [], 0, 0, 0, 0, [], 0, 0, 0, 0, 0, 0, 0, null, null);
    private static readonly BriefingFacts Busy = Empty with
    {
        Diary = [new(new DateTime(2026, 12, 28, 10, 0, 0), 60, "Property valuation", "Nina Brooks", null), new(new DateTime(2026, 12, 28, 14, 30, 0), 30, "Accountant", null, "Zoom")],
        NeedPerson = 2, Drafts = 1, ToCall = 5,
        CallFirst = [new(Guid.Empty, "Omar Haddad", "+447700900123", 80, ["Missed call 2 h ago"], null, null, default)],
        LeadsYesterday = 4, HotYesterday = 1, MessagesYesterday = 1, WonYesterday = 1, WonValue = "GBP 4,500",
    };

    [Theory]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]   // the morning is over
    public void The_briefing_goes_out_from_its_hour_until_four_hours_later(int hour, bool due) =>
        Assert.Equal(due, BriefingRules.InWindow(new DateTime(2026, 12, 28, hour, 59, 0), 7));

    [Fact]
    public void The_email_has_every_part_and_the_telegram_text_no_customer_names()
    {
        var mail = BriefingRules.EmailBody(Busy, BriefingRules.Opening(Busy), App);
        Assert.StartsWith("Good morning. This is Monday 28 December at Harbourline Estates.\n\nStart with the 2 conversations that need a person.", mail);
        Assert.Contains("TODAY\n- 10am, 60 min: Property valuation, Nina Brooks\n- 2:30pm, 30 min: Accountant (Zoom)\n" + App + "/assistant", mail);
        Assert.Contains("- 2 conversations need a person\n- 1 AI draft waits for approval\n", mail);
        Assert.Contains("- Omar Haddad, +447700900123: Missed call 2 h ago\n- and 4 more on the call list\n" + App + "/calls", mail);
        Assert.Contains("- 4 new leads, 1 hot\n- 1 message from customers\n- 1 lead won, GBP 4,500\n", mail);
        Assert.DoesNotContain("SHOP", mail);

        var telegram = BriefingRules.TelegramText(Busy, BriefingRules.Opening(Busy), App);
        Assert.Contains("10am Property valuation\n2:30pm Accountant", telegram);
        Assert.DoesNotContain("Nina", telegram);
        Assert.DoesNotContain("Omar", telegram);
    }

    [Fact]
    public void A_shop_has_its_own_part_and_a_quiet_day_says_so()
    {
        var shop = BriefingRules.Sections(Empty with { Shop = new(3, ["GBP 12", "USD 40.5"], 1) }).Last();
        Assert.Equal(["3 orders yesterday, GBP 12 and USD 40.5 before refunds", "1 product variant is low on stock"], shop.Lines);
        Assert.True(Empty.Quiet);
        Assert.Equal("A quiet start: nothing is in the diary and nobody is waiting.", BriefingRules.Opening(Empty));
        Assert.Equal(["Nothing in the diary."], BriefingRules.Sections(Empty)[0].Lines);
    }

    [Theory]
    [InlineData("Start with the 2 conversations that need a person, then call the 5 people waiting.", true)]
    [InlineData("Two conversations need a person; the first event is at 10am.", true)]
    [InlineData("Start with the 3 conversations that need a person.", false)]
    [InlineData("Seven people are waiting for a call.", false)]
    [InlineData("See https://evil.test for more.", false)]
    [InlineData("", false)]
    public void The_opening_may_only_use_figures_it_was_given(string text, bool good) =>
        Assert.Equal(good, BriefingRules.Problem(text, BriefingRules.Numbers(Busy)) is null);

    [Fact]
    public async Task The_AI_sees_counts_only_and_a_wrong_figure_or_an_error_falls_back_to_the_rules()
    {
        var good = new ScriptedChatClient(answer: _ => """{"opening":"Answer the 2 conversations that need a person first."}""");
        var written = await Writer(good).WriteAsync(Busy, default);
        Assert.Equal(("ai", "Answer the 2 conversations that need a person first."), (written.By, written.Text));
        var prompt = Assert.Single(good.Prompts);
        foreach (var secret in new[] { "Nina", "Omar", "7700", "valuation", "Accountant", "Zoom" }) Assert.DoesNotContain(secret, prompt);

        var wrong = await Writer(new ScriptedChatClient(answer: _ => """{"opening":"99 people are waiting."}""")).WriteAsync(Busy, default);
        Assert.Equal(("rules", BriefingRules.Opening(Busy)), (wrong.By, wrong.Text));
        Assert.Contains("99", wrong.Note);
        Assert.Equal("rules", (await Writer(new ScriptedChatClient(answer: _ => "throw")).WriteAsync(Busy, default)).By);
        Assert.Equal("rules", (await Writer(new ScriptedChatClient(answer: _ => "not json")).WriteAsync(Busy, default)).By);
        Assert.Equal("AI is off.", (await Writer(new ScriptedChatClient(provider: "")).WriteAsync(Busy, default)).Note);

        var unused = new ScriptedChatClient();
        await Writer(unused).WriteAsync(Empty, default);
        Assert.Empty(unused.Prompts);   // a quiet day costs nothing
    }

    private static BriefingWriter Writer(ScriptedChatClient chat)
    {
        var options = Options.Create(new AiOptions());
        return new BriefingWriter(chat, new AiBudget(options, TimeProvider.System), options, NullLogger<BriefingWriter>.Instance);
    }

    [Theory]
    [InlineData("Sent", "Off", "Failed: x", BriefingStatus.Sent)]
    [InlineData("Off", "Off", "Failed: x", BriefingStatus.Failed)]
    [InlineData("Off", "Off", "No recipients", BriefingStatus.Nowhere)]
    public void One_place_reached_is_enough(string telegram, string slack, string email, BriefingStatus expected) =>
        Assert.Equal(expected, BriefingRules.Outcome(new TeamAlertResult(telegram, slack, email)));

    [Theory]
    [InlineData(59.2, "1 hour")]
    [InlineData(45, "45 minutes")]
    [InlineData(120, "2 hours")]
    [InlineData(0.5, "1 minute")]
    public void The_time_left_reads_well(double minutes, string expected) => Assert.Equal(expected, ReminderRules.InTime(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void The_reminder_says_what_who_and_when_in_the_workspaces_time()
    {
        var starts = new DateTime(2027, 7, 1, 9, 0, 0, DateTimeKind.Utc);   // 10am in London in summer
        var id = Guid.NewGuid();
        var e = new DueEvent(true, Guid.NewGuid(), "Property valuation", starts, 60, "Nina Brooks", "+447700900123", id, null, "14 Quay Street");
        Assert.Equal($"⏰ Harbourline Estates: Property valuation with Nina Brooks in 1 hour, at 10am.\n{App}/contacts/{id}",
            ReminderRules.Text(London, e, starts.AddMinutes(-60), App));
        var mail = ReminderRules.EmailBody(London, e, starts.AddMinutes(-60), App);
        Assert.Contains("When: Thursday 1 July at 10am, 60 minutes\nPhone: +447700900123\nNotes: 14 Quay Street", mail);
        Assert.EndsWith("/assistant", ReminderRules.Text(London, e with { ContactId = null }, starts.AddMinutes(-60), App));
    }

    [Fact]
    public void A_typed_time_is_read_in_the_workspaces_zone_and_checked()
    {
        var now = new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal((new DateTime(2027, 7, 1, 9, 0, 0), (string?)null), ReminderRules.Start(London, "2027-07-01", "10:00", now));
        Assert.Contains("clocks go forward", ReminderRules.Start(London, "2027-03-28", "01:30", now).Problem);
        Assert.Contains("passed", ReminderRules.Start(London, "2027-03-01", "11:59", now).Problem);
        Assert.Contains("within a year", ReminderRules.Start(London, "2029-01-01", "10:00", now).Problem);
        Assert.Contains("date and a time", ReminderRules.Start(London, "tomorrow", null, now).Problem);
    }

    [Fact]
    public void The_page_says_what_became_of_a_reminder()
    {
        var now = new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        string State(DateTime starts, DateTime? done, int tries, string? note) => AssistantEndpoints.State(London, now, starts, done, tries, note);
        Assert.Equal("waits", State(now.AddHours(3), null, 0, null));
        Assert.Equal("waits", State(now.AddMinutes(50), null, 1, "Telegram: Failed: x; Slack: Off; Email: Off"));
        Assert.Equal("failed", State(now.AddMinutes(50), null, 3, "Telegram: Failed: x; Slack: Off; Email: Off"));
        Assert.Equal("sent", State(now.AddMinutes(50), now, 1, "Telegram: Sent; Slack: Off; Email: Off"));
        Assert.Equal("nowhere", State(now.AddMinutes(50), now, 1, "Telegram: Off; Slack: Off; Email: No recipients"));
        Assert.Equal("off", State(now.AddMinutes(-5), null, 0, null));   // it started without one
    }

    [Fact]
    public void A_day_starts_at_midnight_in_the_workspaces_zone_even_when_the_clocks_change()
    {
        var london = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
        Assert.Equal(new DateTime(2027, 3, 28, 0, 0, 0), BriefingService.DayStart(new DateOnly(2027, 3, 28), london));
        Assert.Equal(new DateTime(2027, 3, 28, 23, 0, 0), BriefingService.DayStart(new DateOnly(2027, 3, 29), london));   // a 23-hour day
    }
}
