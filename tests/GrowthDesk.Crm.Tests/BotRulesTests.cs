using GrowthDesk.Crm.Api.Bot;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Tests;

/// Day 10 menu bot rules that need no database: reading choices in English and Arabic, picking the language,
/// and what the bot does at each stage.
public sealed class BotRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Workspace Falcon = new()
    {
        Name = "Falcon Sports Academy", BotEnabled = true, TextingStartHour = 8, TextingEndHour = 20,
        BotRegistrationUrl = "https://example.com/falcon/register", BotRenewalUrl = "https://example.com/falcon/renew",
        BotPricing = "Term fees: AED 1,200", BotPricingAr = "رسوم الفصل: 1,200 درهم",
    };

    private static BotTurn Turn(string text, BotStage? stage = null, string? lang = null, int misses = 0, DateTime? at = null,
        bool closed = false, Workspace? ws = null) =>
        BotScript.Next(ws ?? Falcon, new BotContext(stage, lang, misses, at ?? (stage is null ? null : Now), closed), text, "Omar", Now)!;

    [Theory]
    [InlineData("1", BotChoice.Register)]
    [InlineData(" 2. ", BotChoice.Renew)]
    [InlineData("٣", BotChoice.Pricing)]          // Arabic-Indic digit
    [InlineData("۴", BotChoice.Staff)]            // Persian digit
    [InlineData("0", BotChoice.Menu)]
    [InlineData("/start", BotChoice.Menu)]
    [InlineData("القائمة", BotChoice.Menu)]
    [InlineData("مرحبا", BotChoice.Greeting)]
    [InlineData("السلام عليكم", BotChoice.Greeting)]
    [InlineData("Hi there", BotChoice.Greeting)]
    [InlineData("الأسعار؟", BotChoice.Pricing)]
    [InlineData("I want to renew", BotChoice.Renew)]
    [InlineData("hi, prices?", BotChoice.Pricing)]   // the specific word beats the greeting
    [InlineData("أريد التحدث مع موظف", BotChoice.Staff)]
    [InlineData("English", BotChoice.English)]
    [InlineData("عربي", BotChoice.Arabic)]
    [InlineData("ok thanks", BotChoice.None)]
    [InlineData("What time does the U10 class start on Saturday, please?", BotChoice.None)]   // a question, not a choice
    public void Reads_menu_numbers_and_keywords_in_both_languages(string text, BotChoice expected) =>
        Assert.Equal(expected, BotScript.Parse(text));

    [Theory]
    [InlineData("مرحبا", null, "ar")]
    [InlineData("hello", "ar", "en")]
    [InlineData("2", "ar", "ar")]      // a number keeps the language so far
    [InlineData("2", null, "en")]
    [InlineData("عربي", "en", "ar")]
    public void Picks_the_language_from_the_message(string text, string? current, string expected) =>
        Assert.Equal(expected, BotScript.Language(text, BotScript.Parse(text), current));

    [Fact]
    public void The_first_message_gets_the_welcome_and_menu_in_its_language()
    {
        var ar = Turn("مرحبا");
        Assert.Equal(("ar", BotStage.Menu, false), (ar.Language, ar.Stage, ar.Handoff));
        Assert.Contains("تسجيل جديد", ar.Reply);
        Assert.Contains("Omar", ar.Reply);

        var en = Turn("Hi, what are the U10 class timings?");
        Assert.Equal("en", en.Language);
        Assert.Contains("1. New registration", en.Reply);
    }

    [Fact]
    public void Choices_answer_with_the_workspace_links_and_prices()
    {
        Assert.Contains("https://example.com/falcon/register", Turn("1", BotStage.Menu, "en").Reply);
        Assert.Contains("https://example.com/falcon/renew", Turn("٢", BotStage.Menu, "ar").Reply);
        Assert.Contains("1,200 درهم", Turn("3", BotStage.Menu, "ar").Reply);
        var prices = Turn("prices", BotStage.Menu, "en");
        Assert.Contains("AED 1,200", prices.Reply);
        Assert.Equal((BotStage.Menu, 0, false), (prices.Stage, prices.Misses, prices.Handoff));
    }

    [Fact]
    public void Four_hands_the_thread_to_a_person()
    {
        var t = Turn("4", BotStage.Menu, "en");
        Assert.True(t.Handoff);
        Assert.Equal(BotStage.Staff, t.Stage);
        Assert.Contains("08:00–20:00", t.Reply);
        Assert.NotNull(t.HumanReason);
    }

    [Fact]
    public void Two_replies_in_a_row_that_are_not_choices_go_to_a_person()
    {
        var first = Turn("blah blah", BotStage.Menu, "en");
        Assert.Equal((1, false), (first.Misses, first.Handoff));
        Assert.Contains("1 to 4", first.Reply);
        var second = Turn("blah blah", BotStage.Menu, "en", misses: 1);
        Assert.True(second.Handoff);
        Assert.Equal(BotStage.Staff, second.Stage);
    }

    [Fact]
    public void Once_a_person_has_the_thread_the_bot_stays_quiet_until_menu_or_a_closed_thread()
    {
        Assert.Null(BotScript.Next(Falcon, new BotContext(BotStage.Staff, "en", 0, Now, false), "hello?", "Omar", Now));
        Assert.Null(BotScript.Next(Falcon, new BotContext(BotStage.Staff, "en", 0, Now, false), "1", "Omar", Now));
        Assert.Equal(BotStage.Menu, Turn("menu", BotStage.Staff, "en").Stage);
        Assert.Equal(BotStage.Menu, Turn("hello", BotStage.Staff, "en", closed: true).Stage);
    }

    [Fact]
    public void A_menu_older_than_a_day_starts_over_with_the_welcome()
    {
        var t = Turn("blah", BotStage.Menu, "en", misses: 1, at: Now.AddHours(-30));
        Assert.Equal((0, false), (t.Misses, t.Handoff));
        Assert.Contains("Welcome", t.Reply);
    }

    [Fact]
    public void A_missing_link_or_price_list_hands_over_instead_of_sending_nothing()
    {
        var bare = new Workspace { Name = "Bare", BotEnabled = true };
        Assert.True(Turn("1", BotStage.Menu, "en", ws: bare).Handoff);
        Assert.True(Turn("3", BotStage.Menu, "en", ws: bare).Handoff);
    }

    [Fact]
    public void Runs_only_on_whatsapp_and_telegram_where_switched_on()
    {
        Assert.True(BotScript.Runs(Falcon, MessageChannel.WhatsApp));
        Assert.True(BotScript.Runs(Falcon, MessageChannel.Telegram));
        Assert.False(BotScript.Runs(Falcon, MessageChannel.Sms));
        Assert.False(BotScript.Runs(Falcon, MessageChannel.WebChat));
        Assert.False(BotScript.Runs(new Workspace { BotEnabled = false }, MessageChannel.WhatsApp));
    }
}
