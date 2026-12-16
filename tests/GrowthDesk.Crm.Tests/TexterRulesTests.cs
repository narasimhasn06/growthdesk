using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;

namespace GrowthDesk.Crm.Tests;

/// Day 11 AI texter rules, no database: what the patterns read in a reply, and what the texter says next.
public sealed class TexterRulesTests
{
    private static readonly Workspace Ws = new() { Name = "Harbourline Estates", TexterEnabled = true };

    [Theory]
    [InlineData("Hopefully by March", TexterField.Timeframe, "Hopefully by March", null, null)]
    [InlineData("in 3 months", TexterField.Timeframe, "in 3 months", null, null)]
    [InlineData("not sure yet", TexterField.Timeframe, "Not sure yet", null, null)]
    [InlineData("about £450k", TexterField.Budget, null, "about £450k", null)]
    [InlineData("£1,200 pcm", TexterField.Budget, null, "£1,200 pcm", null)]
    [InlineData("Clapham", TexterField.Area, null, null, "Clapham")]
    [InlineData("SW11 or nearby", TexterField.Area, null, null, "SW11")]
    [InlineData("I am in Leeds", null, null, null, "Leeds")]
    [InlineData("We want to move in March, budget £400k, looking in Clapham", null, "March", "£400k", "Clapham")]
    [InlineData("hello", TexterField.Area, null, null, null)]
    [InlineData("I may move later", TexterField.Timeframe, null, null, null)]
    public void Patterns_read_the_answers(string text, TexterField? asking, string? timeframe, string? budget, string? area)
    {
        var r = TexterExtract.Read(text, asking);
        Assert.Equal((timeframe, budget, area), (r.Timeframe, r.Budget, r.Area));
    }

    [Theory]
    [InlineData("How much is your commission?", "Asked about prices or fees.")]
    [InlineData("What are your fees?", "Asked about prices or fees.")]
    [InlineData("Can someone call me?", "Asked to talk to a person.")]
    [InlineData("I want to speak to a real person", "Asked to talk to a person.")]
    [InlineData("This is ridiculous, I'll be contacting my solicitor", "Mentions a legal or safety matter.")]
    [InlineData("I'm not happy with how this has been handled", "Sounds upset.")]
    public void Some_replies_always_go_to_a_person(string text, string reason)
    {
        Assert.Equal(reason, TexterRules.HandoffReason(TexterExtract.Read(text, TexterField.Budget)));
    }

    [Fact]
    public void Stating_a_budget_is_not_a_price_question()
    {
        Assert.Null(TexterRules.HandoffReason(TexterExtract.Read("Our budget is around £400k", TexterField.Budget)));
    }

    [Fact]
    public void Three_answers_in_three_replies_end_qualified()
    {
        var s = new TexterState(null, null, null, null, null, 0);
        var turn = Step(ref s, "after 5pm is fine", "Sam");
        Assert.Equal("Thanks Sam! A few quick questions so the right person calls you. Question 1 of 3: When are you hoping to move?", turn.Reply);
        Assert.Equal(TexterField.Timeframe, turn.Asking);
        Assert.Contains("Question 2 of 3", Step(ref s, "Next spring", "Sam").Reply);
        Assert.Contains("Question 3 of 3", Step(ref s, "£400k", "Sam").Reply);
        turn = Step(ref s, "Clapham", "Sam");
        Assert.True(turn.Done);
        Assert.Equal(QualifyStatus.Qualified, turn.Status);
        Assert.Equal(("Next spring", "£400k", "Clapham"), (turn.Timeframe, turn.Budget, turn.Area));
        Assert.StartsWith("Thanks Sam, that's everything", turn.Reply);
    }

    [Fact]
    public void Everything_in_one_reply_ends_at_once()
    {
        var s = new TexterState(null, null, null, null, null, 0);
        var turn = Step(ref s, "Moving in March, budget £400k, looking in Clapham", null);
        Assert.True(turn.Done);
        Assert.StartsWith("Thanks, that's everything", turn.Reply);
    }

    [Fact]
    public void Two_misses_in_a_row_hand_over_and_an_answer_resets_the_count()
    {
        var s = new TexterState(QualifyStatus.Asking, TexterField.Budget, "March", null, null, 0);
        var turn = Step(ref s, "hmm", null);
        Assert.Equal((1, false), (turn.Misses, turn.Handoff));
        Assert.StartsWith("Sorry, I didn't catch that.", turn.Reply);
        turn = Step(ref s, "£300k", null);
        Assert.Equal((0, TexterField.Area), (turn.Misses, turn.Asking));
        Step(ref s, "??", null);
        turn = Step(ref s, "...", null);
        Assert.True(turn.Handoff);
        Assert.Equal("Two replies in a row didn't answer the question.", turn.Reason);
    }

    [Fact]
    public void A_handoff_keeps_the_answers_so_far()
    {
        var s = new TexterState(QualifyStatus.Asking, TexterField.Budget, "March", null, null, 0);
        var turn = Step(ref s, "What do you charge?", null);
        Assert.Equal((true, QualifyStatus.HandedOver, "March"), (turn.Handoff, turn.Status, turn.Timeframe));
        Assert.Contains("passed this to a member of our team", turn.Reply);
    }

    [Fact]
    public void The_workspace_questions_are_used_word_for_word()
    {
        var ws = new Workspace { Name = "X", TexterEnabled = true, TexterTimeframeQuestion = "When do you need it by?" };
        var turn = TexterRules.Next(ws, new TexterState(null, null, null, null, null, 0), TexterReading.Nothing, null);
        Assert.EndsWith("Question 1 of 3: When do you need it by?", turn.Reply);
    }

    [Fact]
    public void Runs_only_where_switched_on_and_only_on_text_channels()
    {
        Assert.True(TexterRules.Runs(Ws, MessageChannel.Sms));
        Assert.True(TexterRules.Runs(Ws, MessageChannel.WhatsApp));
        Assert.False(TexterRules.Runs(Ws, MessageChannel.Email));
        Assert.False(TexterRules.Runs(new Workspace(), MessageChannel.Sms));
    }

    [Fact]
    public void The_model_never_sees_the_phone_or_name_but_keeps_the_amount()
    {
        var masked = TexterReader.Mask("I'm Sam Jones, call 07700 900123, budget £450,000", ["Sam", "Jones", "Sam Jones"]);
        Assert.DoesNotContain("Sam", masked);
        Assert.DoesNotContain("900123", masked);
        Assert.Contains("£450,000", masked);
    }

    [Fact]
    public void Flags_from_the_patterns_are_added_to_the_models_reading()
    {
        var ai = new TexterReading("March", null, null, MessageMood.Neutral, false, false, false, "ai");
        var rules = new TexterReading(null, null, null, MessageMood.Negative, true, false, false, "rules");
        var merged = TexterReader.Merge(ai, rules);
        Assert.Equal(("March", MessageMood.Negative, true, "ai"), (merged.Timeframe, merged.Mood, merged.WantsPerson, merged.By));
    }

    [Fact]
    public void The_models_json_is_read_safely()
    {
        var r = TexterReader.Parse("""{"timeframe":"next spring","budget":null,"area":"[customer]'s road","mood":"furious","priceQuestion":"true"}""");
        Assert.NotNull(r);
        Assert.Equal(("next spring", (string?)null, (string?)null, MessageMood.Neutral, true), (r!.Timeframe, r.Budget, r.Area, r.Mood, r.PriceQuestion));
        Assert.Null(TexterReader.Parse("no json here"));
    }

    [Fact]
    public void Answers_the_form_already_gave_are_not_asked_again()
    {
        var quiz = TexterExtract.FromForm("What's my home worth?: Ready to sell in 3 months",
            "Result: Ready to sell in 3 months\nScore: 82\nProperty type: Semi-detached\nTimeline: 0-3 months");
        Assert.Equal("0-3 months", quiz.Timeframe);
        var turn = TexterRules.Next(Ws, new TexterState(null, null, null, null, null, 0), TexterExtract.Read("Hi", null), "Oscar", quiz);
        Assert.Equal("Thanks Oscar! From your enquiry I have when: 0-3 months, so I'll skip that. " +
            "Question 2 of 3: Roughly what budget or price range do you have in mind?", turn.Reply);
        Assert.Equal((TexterField.Budget, "0-3 months"), (turn.Asking, turn.Timeframe));
    }

    [Theory]
    [InlineData("Meta lead ad: Spring valuation offer", "when are you looking to sell: Within 6 months\nAd: Free valuation - Kingsbridge", "Within 6 months", null, null)]
    [InlineData("Buyer", "Budget: up to £300k\nArea: SW11 4AB\n2026-12-16 15:51 UTC, Website form:", null, "up to £300k", "SW11 4AB")]
    [InlineData("Website form: Nina Brooks", "Hi, I'd like a valuation for my 2-bed flat near the station.", null, null, null)]
    public void The_form_is_read_for_answers_only(string title, string notes, string? timeframe, string? budget, string? area)
    {
        var f = TexterExtract.FromForm(title, notes);
        Assert.Equal((timeframe, budget, area), (f.Timeframe, f.Budget, f.Area));
    }

    [Fact]
    public void The_form_counts_only_on_the_first_turn_and_the_reply_wins()
    {
        var form = new TexterReading("Within 6 months", null, null, MessageMood.Neutral, false, false, false, "form");
        var turn = TexterRules.Next(Ws, new TexterState(null, null, null, null, null, 0), TexterExtract.Read("Next spring", null), null, form);
        Assert.Equal("Next spring", turn.Timeframe);
        Assert.StartsWith("Thanks! A few quick questions", turn.Reply);
        var later = TexterRules.Next(Ws, new TexterState(QualifyStatus.Asking, TexterField.Timeframe, null, null, null, 0),
            TexterExtract.Read("hmm", TexterField.Timeframe), null, form);
        Assert.Null(later.Timeframe);
    }

    private static TexterTurn Step(ref TexterState s, string text, string? name)
    {
        var turn = TexterRules.Next(Ws, s, TexterExtract.Read(text, s.Asking), name);
        s = new TexterState(turn.Status, turn.Asking, turn.Timeframe, turn.Budget, turn.Area, turn.Misses);
        return turn;
    }
}
