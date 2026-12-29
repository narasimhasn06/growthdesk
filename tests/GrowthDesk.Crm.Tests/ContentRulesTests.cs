using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Tests;

/// Day 33: the content calendar's rules, without a database or an AI.
public sealed class ContentRulesTests
{
    private const string Facts = "A valuation is free and takes about an hour, Monday to Saturday from 9am. A term costs AED 1,100. Brothers and sisters get 10% off.";

    private static ContentText Post(string caption) => new("A topic", caption, "#Home", []);
    private static ContentText Video(params ContentScene[] scenes) => new("A topic", "Watch this.", "#Home", scenes);
    private static ContentScene Scene(int seconds, string say = "Open the curtains.") => new(seconds, "A living room", say, "Light first");
    private static string? Check(string caption, string language = "en") => ContentRules.Problem(Post(caption), ContentChannel.Instagram, ContentFormat.Post, language, Facts);

    [Theory]
    [InlineData("2027-01-04", "2027-01-04")]
    [InlineData("2027-01-10", "2027-01-04")]   // a Sunday belongs to the week before it
    [InlineData("2027-01-01", "2026-12-28")]
    public void A_week_starts_on_monday(string day, string monday) => Assert.Equal(DateOnly.Parse(monday), ContentRules.Monday(DateOnly.Parse(day)));

    [Theory]
    [InlineData(1, "2027-01-04")]
    [InlineData(6, "2027-01-09")]
    [InlineData(0, "2027-01-10")]
    public void Sunday_is_the_last_day_of_the_week(int day, string date) => Assert.Equal(DateOnly.Parse(date), ContentRules.DayIn(new(2027, 1, 4), day));

    [Theory]
    [InlineData("2026-12-28", true)]
    [InlineData("2026-12-29", false)]   // not a Monday
    [InlineData("2026-12-21", false)]   // over
    [InlineData("2027-02-22", true)]
    [InlineData("2027-03-01", false)]   // more than 8 weeks ahead
    public void Only_this_week_and_the_next_eight_are_planned(string week, bool ok) =>
        Assert.Equal(ok, ContentRules.WeekProblem(DateOnly.Parse(week), new(2026, 12, 29)) is null);

    [Theory]
    [InlineData("Three quick checks before the photos. 1. Lamps on. 2. Bins out. 3. Curtains open.")]
    [InlineData("A valuation is free. Message us for a slot from 9am.")]
    [InlineData("Brothers and sisters get 10% off, and a term is AED 1100.")]
    public void Tips_and_known_figures_pass(string caption) => Assert.Null(Check(caption));

    [Theory]
    [InlineData("Sell 20 days faster.", "20 isn't in the facts")]
    [InlineData("Only £5 today.", "5 isn't in the facts")]           // small, but money
    [InlineData("Get 5% off this week.", "5 isn't in the facts")]
    [InlineData("AED 7 a session.", "7 isn't in the facts")]
    [InlineData("See more at www.example.com", "link or an address")]
    [InlineData("Ask @harbourline", "link or an address")]
    [InlineData("A sale is guaranteed.", "“guaranteed” is a promise")]
    [InlineData("Hello [name], welcome.", "a gap to fill in: [name]")]
    [InlineData("الحصة الأولى مجانية", "should be in English")]
    [InlineData("", "The caption is empty")]
    public void Inventions_links_promises_and_gaps_are_held(string caption, string why) => Assert.Contains(why, Check(caption));

    [Fact]
    public void Arabic_is_checked_as_arabic()
    {
        Assert.Null(Check("الرسوم ١٬١٠٠ درهم والحصة التجريبية مجانية", "ar"));
        Assert.Contains("900", Check("الرسوم ٩٠٠ درهم", "ar"));
        Assert.Contains("promise", Check("نتائج مضمونة لكل لاعب", "ar"));
        Assert.Contains("should be in Arabic", Check("The first session is free", "ar"));
    }

    [Fact]
    public void A_caption_fits_its_channel()
    {
        var text = Post(new string('a', 600));
        Assert.Null(ContentRules.ShapeProblem(text, ContentChannel.Instagram, ContentFormat.Post));
        Assert.Contains("at most 500", ContentRules.ShapeProblem(text with { Script = [Scene(10), Scene(10)] }, ContentChannel.TikTok, ContentFormat.Video));
    }

    [Fact]
    public void A_script_can_be_filmed_and_said()
    {
        string? P(ContentText t) => ContentRules.Problem(t, ContentChannel.YouTube, ContentFormat.Video, "en", Facts);
        Assert.Null(P(Video(Scene(3), Scene(10), Scene(10))));
        Assert.Contains("2 to 8 scenes", P(Video(Scene(20))));
        Assert.Contains("lasts 6 seconds", P(Video(Scene(3), Scene(3))));
        Assert.Contains("lasts 90 seconds", P(Video(Scene(30), Scene(30), Scene(30))));
        Assert.Contains("what is seen", P(Video(Scene(10), Scene(10) with { Shot = "" })));
        Assert.Contains("Scene 1 has more words", P(Video(Scene(3, "one two three four five six seven eight nine ten"), Scene(12))));
        Assert.Contains("40 isn't in the facts", P(Video(Scene(3), Scene(12, "We sold 40 homes."))));
        Assert.Contains("Only a video", ContentRules.ShapeProblem(Video(Scene(20)), ContentChannel.Instagram, ContentFormat.Post));
    }

    [Fact]
    public void A_scene_gets_the_seconds_its_words_need()
    {
        var script = ContentRules.Stretch([Scene(3, "one two three four five six seven eight nine ten eleven"), Scene(12)]);
        Assert.Equal([4, 12], script.Select(s => s.Seconds));
        Assert.Null(ContentRules.Problem(Video([.. script]), ContentChannel.YouTube, ContentFormat.Video, "en", Facts));
    }

    [Fact]
    public void Hashtags_are_cleaned_and_five_at_most()
    {
        Assert.Equal("#Homestaging #Sellingtips #كرة_القدم", ContentRules.Tags(["Home staging", "#Selling tips!", "homestaging", "كرة القدم", "a"]));
        Assert.Equal(5, ContentRules.Tags(["one1", "two2", "three3", "four4", "five5", "six6"]).Split(' ').Length);
    }

    [Theory]
    [InlineData(ContentChannel.YouTube, ContentFormat.Post, "en", 9, "A good theme", "takes videos only")]
    [InlineData(ContentChannel.Facebook, ContentFormat.Post, "fr", 9, "A good theme", "English or Arabic")]
    [InlineData(ContentChannel.Facebook, ContentFormat.Post, "ar", 3, "A good theme", "between 6am and 10pm")]
    [InlineData(ContentChannel.Facebook, ContentFormat.Post, "ar", 9, "Hm", "theme of 5 to 200")]
    [InlineData(ContentChannel.TikTok, ContentFormat.Video, "ar", 9, "A good theme", null)]
    public void A_slot_makes_sense(ContentChannel channel, ContentFormat format, string language, int hour, string theme, string? why)
    {
        var problem = ContentRules.SlotProblem(new() { Day = 1, Hour = hour, Channel = channel, Format = format, Language = language, Theme = theme });
        if (why is null) Assert.Null(problem); else Assert.Contains(why, problem);
    }

    [Fact]
    public void Cutting_never_leaves_half_an_emoji() => Assert.Equal("ab", ContentRules.Cut("ab🐶c", 3));

    [Fact]
    public void A_script_survives_saving()
    {
        ContentScene[] script = [new(4, "A \"wide\" shot", "أهلاً", "It's on"), Scene(10)];
        Assert.Equal(script, ContentRules.Read(ContentRules.Save(script)));
        Assert.Empty(ContentRules.Read(""));
    }

    [Theory]
    [InlineData("no json")]
    [InlineData("""{"topic":"T","caption":""}""")]
    [InlineData("""{"topic":"T","caption":"C","hashtags":[]}""")]   // a video without its script
    [InlineData("""{"topic":"T","caption":"C","script":"no list"}""")]
    public void An_unusable_answer_is_no_text(string json) => Assert.Null(ContentWriter.Parse(json, ContentFormat.Video));

    [Fact]
    public void A_topic_starts_with_a_capital() =>
        Assert.Equal("Reporting repairs", ContentWriter.Parse("""{"topic":"reporting repairs","caption":"C","hashtags":[]}""", ContentFormat.Post)!.Topic);

    [Theory]
    [InlineData("", "friendly and plain")]
    [InlineData("Kind and reassuring, written for parents. Say the front desk will confirm details. Sign off as \"Falcon\".", "Kind and reassuring, written for parents")]
    public void A_post_takes_only_the_tone_from_the_house_style(string style, string tone) => Assert.Equal(tone, ContentWriter.Tone(style));

    [Fact]
    public void The_prompt_holds_the_facts_and_the_wish_and_the_day()
    {
        var b = new ContentBrief("Falcon", "sports", "", Facts, ["Salmon Bites"], new(2027, 1, 6), ContentChannel.Facebook, ContentFormat.Video, "ar", "A first trial", ["Old topic"], "Shorter", ["Another theme"]);
        var user = ContentWriter.UserPrompt(b);
        foreach (var part in new[] { "AED 1,100", "Products: Salmon Bites", "Wednesday 6 January", "Modern Standard Arabic", "Old topic", "<other>\nAnother theme", "<wish>Shorter</wish>", "4 to 6 scenes" }) Assert.Contains(part, user);
        Assert.Contains("\"script\"", ContentWriter.SystemPrompt(b));
        Assert.DoesNotContain("\"script\"", ContentWriter.SystemPrompt(b with { Format = ContentFormat.Post }));
    }
}
