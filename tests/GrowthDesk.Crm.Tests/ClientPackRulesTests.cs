using GrowthDesk.Crm.Api.ClientPacks;

namespace GrowthDesk.Crm.Tests;

/// Day 37 without a database: the questions, the price book, the sums, the comparison and the checklist.
public sealed class ClientPackRulesTests
{
    private static readonly AiUnit Assumed = new(CostRules.AssumedAiUsd, 0);
    private static PackAnswers A(params (string Key, string Value)[] x) => new(x.ToDictionary(v => v.Key, v => v.Value));
    private static CostLine Line(string stack, PackAnswers a, string starts) => CostRules.For(stack, a, Assumed).Lines.Single(l => l.What.StartsWith(starts, StringComparison.Ordinal));

    // ---- questions ----

    [Fact]
    public void Every_question_has_a_reason_and_choices_have_options()
    {
        Assert.Equal(6, PackQuestions.Groups.Count);
        Assert.All(PackQuestions.All.Values, q =>
        {
            Assert.True(q.Why.Length > 5);
            Assert.Equal(q.Kind is "choice" or "many", q.Options.Count > 0);
        });
        Assert.All(StackRules.Needed, k => Assert.Contains(k, PackQuestions.All.Keys));
    }

    [Theory]
    [InlineData("runs", "900", true)]
    [InlineData("runs", "", true)]
    [InlineData("runs", "-1", false)]
    [InlineData("runs", "1.5", false)]
    [InlineData("runs", "1,000", false)]
    [InlineData("runs", "10000001", false)]
    [InlineData("country", "GB", true)]
    [InlineData("country", "Mars", false)]
    [InlineData("needs", "sms,email", true)]
    [InlineData("needs", "sms,telepathy", false)]
    [InlineData("nonsense", "x", false)]
    public void An_answer_is_checked_by_its_kind(string key, string value, bool fine) => Assert.Equal(fine, PackQuestions.Problem(key, value) is null);

    [Theory]
    [InlineData("The Brevo key is in Bitwarden, folder Client", false)]
    [InlineData("The password is stored in their own password manager", false)]
    [InlineData("https://example.com/handover/2026-12-31-growthdesk-everyday-guide", false)]
    [InlineData("narasimha.automation1234567890@example.com", false)]
    [InlineData("password: Sommer2026!", true)]
    [InlineData("api key = 9f8e7d6c5b", true)]
    [InlineData("xkeysib-abcdef0123456789", true)]
    [InlineData("a3f9c1d27b8e4f60a5c2d9e8b7f61234", true)]
    public void A_note_that_holds_a_key_is_noticed(string text, bool secret) => Assert.Equal(secret, PackQuestions.LooksSecret(text));

    // ---- prices ----

    [Fact]
    public void Every_price_has_a_source_and_a_date()
    {
        Assert.Equal(PriceBook.All.Count, PriceBook.All.Select(p => p.Key).Distinct().Count());
        Assert.All(PriceBook.All, p =>
        {
            Assert.StartsWith("https://", p.Source);
            Assert.True(p.Usd > 0 && p.ReadOn >= new DateOnly(2026, 12, 31));
            Assert.True(p.FirstHand || p.Note is not null);   // a second-hand price says so
        });
    }

    [Fact]
    public void The_price_book_is_old_after_90_days()
    {
        Assert.False(PriceBook.IsStale(PriceBook.Oldest.AddDays(90)));
        Assert.True(PriceBook.IsStale(PriceBook.Oldest.AddDays(91)));
    }

    // ---- costs ----

    [Theory]
    [InlineData("250", "3", 19.99)]      // 750 tasks, the last that fit
    [InlineData("251", "3", 69)]
    [InlineData("1000", "2", 69)]
    public void Zapier_counts_actions(string runs, string steps, decimal usd) => Assert.Equal(usd, Line(CostRules.Zapier, A(("runs", runs), ("steps", steps)), "Zapier").Usd);

    [Fact]
    public void A_volume_above_the_price_book_has_no_price_and_the_total_says_at_least()
    {
        var e = CostRules.For(CostRules.Zapier, A(("runs", "1000"), ("steps", "3"), ("emails", "2000")), Assumed);
        Assert.Null(e.Lines[0].Usd);
        Assert.Equal((9m, true), (e.Total, e.AtLeast));
    }

    [Fact]
    public void Make_counts_the_trigger_too_and_n8n_counts_runs()
    {
        var a = A(("runs", "2500"), ("steps", "3"));
        Assert.Equal(12m, Line(CostRules.Make, a, "Make").Usd);                       // 2,500 × 4 = 10,000 credits
        Assert.Null(Line(CostRules.Make, A(("runs", "2501"), ("steps", "3")), "Make").Usd);
        Assert.Equal(20m, Line(CostRules.N8nCloud, a, "n8n Cloud").Usd);
        Assert.Equal(50m, Line(CostRules.N8nCloud, A(("runs", "2501")), "n8n Cloud").Usd);
        Assert.Null(Line(CostRules.N8nCloud, A(("runs", "10001")), "n8n Cloud").Usd);
    }

    [Fact]
    public void WhatsApp_is_priced_by_country_and_the_first_1000_replies_are_free()
    {
        var a = A(("country", "GB"), ("waTemplates", "600"), ("waMarketing", "100"), ("waReplies", "1500"));
        Assert.Equal(13.2m, Line(CostRules.Own, a, "WhatsApp reminders").Usd);
        Assert.Equal(6.35m, Line(CostRules.Own, a, "WhatsApp offers").Usd);
        Assert.Equal(11m, Line(CostRules.Own, a, "WhatsApp replies").Usd);
        Assert.Equal(0m, Line(CostRules.Own, A(("country", "GB"), ("waReplies", "1000")), "WhatsApp replies").Usd);
    }

    [Theory]
    [InlineData("AE")]
    [InlineData("other")]
    [InlineData("")]
    public void A_country_without_a_price_is_shown_as_missing(string country) => Assert.Null(Line(CostRules.Own, A(("country", country), ("sms", "100")), "Text messages").Usd);

    [Fact]
    public void GoHighLevel_adds_its_AI_plan_and_its_own_email_price()
    {
        var small = A(("country", "GB"), ("emails", "10000"), ("aiMessages", "1000"), ("needs", "whatsapp"));
        Assert.Equal((6.75m, 50m, 10m), (Line(CostRules.HighLevel, small, "Email").Usd, Line(CostRules.HighLevel, small, "AI Employee").Usd, Line(CostRules.HighLevel, small, "WhatsApp add-on").Usd));
        Assert.Equal(97m, Line(CostRules.HighLevel, A(("aiMessages", "1001")), "AI Employee").Usd);
        Assert.Equal(97m, Line(CostRules.HighLevel, A(("voiceMinutes", "101")), "AI Employee").Usd);
    }

    [Theory]
    [InlineData("75", 6)]
    [InlineData("275", 22)]
    [InlineData("375", 30)]
    public void The_receptionist_is_priced_by_the_minute(string minutes, decimal usd)
    {
        var e = CostRules.For(CostRules.Own, A(("voiceMinutes", minutes)), Assumed);
        Assert.Equal(usd, e.Lines.Single(l => l.What.StartsWith("AI receptionist", StringComparison.Ordinal)).Usd);
        Assert.True(e.AtLeast);   // the phone line and the model come on top
    }

    [Fact]
    public void The_AI_line_says_whether_its_price_was_measured()
    {
        var a = A(("aiMessages", "2000"));
        Assert.Contains("assumed", CostRules.For(CostRules.Own, a, Assumed).Lines[^1].How);
        var measured = CostRules.For(CostRules.Own, a, new(0.0005m, 12)).Lines[^1];
        Assert.Equal(1m, measured.Usd);
        Assert.Contains("12 AI call summaries", measured.How);
    }

    [Fact]
    public void Every_line_with_a_plan_names_a_price_that_is_in_the_book()
    {
        foreach (var country in new[] { "GB", "US", "AE", "IN", "other" })
            foreach (var stack in CostRules.Stacks)
                Assert.All(CostRules.For(stack, A(("country", country), ("crm", "none"), ("runs", "900"), ("steps", "4"), ("emails", "3000"), ("sms", "9"), ("waTemplates", "9"), ("waMarketing", "9"),
                    ("waReplies", "1009"), ("voiceMinutes", "300"), ("aiMessages", "10")), Assumed).Lines, l => Assert.All(l.Prices, k => Assert.NotNull(PriceBook.Find(k))));
    }

    // ---- comparison ----

    [Fact]
    public void Data_that_must_stay_rules_out_the_cloud_only_tools()
    {
        var a = A(("country", "GB"), ("crm", "replace"), ("needs", "inbox"), ("runs", "900"), ("hosting", "own"), ("keeper", "freelancer"));
        var ranked = StackRules.Compare(a, Assumed);
        Assert.Equal(new HashSet<string> { CostRules.N8nCloud, CostRules.Zapier, CostRules.Make, CostRules.HighLevel }, ranked.Where(s => s.Verdict == "No").Select(s => s.Key).ToHashSet());
        Assert.Equal(CostRules.Own, StackRules.Recommend(a, ranked));
    }

    [Fact]
    public void A_small_shop_with_a_CRM_and_nobody_technical_gets_a_simple_tool()
    {
        var a = A(("country", "US"), ("crm", "keep"), ("needs", "capture,followup,email"), ("runs", "350"), ("steps", "2"), ("emails", "2500"), ("hosting", "any"), ("keeper", "nobody"), ("budget", "60"));
        var ranked = StackRules.Compare(a, Assumed);
        Assert.Equal((CostRules.Make, "Fits"), (ranked[0].Key, ranked[0].Verdict));
        Assert.Contains(ranked.Single(s => s.Key == CostRules.N8nOwn).Points, p => p is { Kind: "against", Question: "keeper" });
    }

    [Fact]
    public void Nothing_is_recommended_before_the_needed_answers_are_there()
    {
        var a = A(("country", "GB"), ("crm", "none"));
        Assert.Equal(["needs", "runs", "hosting", "keeper"], StackRules.Missing(a));
        Assert.Null(StackRules.Recommend(a, StackRules.Compare(a, Assumed)));
    }

    [Fact]
    public void An_unknown_price_never_counts_as_within_the_budget()
    {
        var zapier = StackRules.One(CostRules.Zapier, A(("runs", "5000"), ("steps", "5"), ("budget", "100")), Assumed);
        Assert.True(zapier.Cost.AtLeast);
        Assert.DoesNotContain(zapier.Points, p => p is { Kind: "for", Question: "budget" });
    }

    // ---- checklist ----

    [Fact]
    public void The_checklist_holds_only_what_the_client_needs()
    {
        static HashSet<string> Keys(PackAnswers a, string stack) => [.. HandoverRules.For(a, stack).Select(i => i.Key)];
        var plain = Keys(A(("needs", "capture")), CostRules.Make);
        Assert.DoesNotContain(plain, k => k is "whatsapp" or "sms" or "voice" or "opt-out" or "payments" or "approver" or "backup" or "updates" or "consent");
        var full = Keys(A(("needs", "whatsapp,sms,email,voice,payments,aireplies"), ("consent", "no")), CostRules.Own);
        Assert.Equal(HandoverRules.All.Count, full.Count);
    }

    // ---- the blank papers ----

    [Fact]
    public void The_blank_questionnaire_and_checklist_hold_what_the_app_holds()
    {
        var folder = Path.Combine(Root(), "docs", "client-packs");
        var questions = File.ReadAllText(Path.Combine(folder, "discovery-questionnaire.md"));
        Assert.All(PackQuestions.All.Values, q => { Assert.Contains(q.Text, questions); Assert.All(q.Options, o => Assert.Contains(o.Label, questions)); });
        var checklist = File.ReadAllText(Path.Combine(folder, "handover-checklist.md"));
        Assert.All(HandoverRules.All, i => Assert.Contains(i.Text, checklist));
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
}
