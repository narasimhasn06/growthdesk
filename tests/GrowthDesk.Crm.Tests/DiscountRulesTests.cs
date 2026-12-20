using GrowthDesk.Crm.Api.Commerce;

namespace GrowthDesk.Crm.Tests;

/// Day 21: when a product gets a discount suggestion and how much, the AI's limits, the codes, and how the AI's answer is read.
public sealed class DiscountRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static ProductSignal Signal(int stock, int sold30 = 0, int prev30 = 0, int expiring = 0, int inDays = 0, decimal price = 10m) =>
        new(Guid.NewGuid(), 1, "Salmon Crunch Bites", price, stock, sold30, prev30, expiring, expiring > 0 ? Today.AddDays(inDays) : null);

    [Fact]
    public void Stock_that_wont_sell_before_its_best_before_date_gets_a_clearance()
    {
        // 60 near their date in 12 days; at 0.6 a day about 7 sell, 53 left: most of it at risk, so 25%, ending 2 days early
        var c = DiscountRules.Suggest(Signal(200, 18, 20, 60, 12), Today, 10, 30)!;
        Assert.Equal((SuggestionKind.Expiring, 25, 10, 10), (c.Kind, c.Percent, c.Days, c.MaxDays));
        Assert.Contains("60 units are best before 1 Jan (12 days)", c.Reason);
        Assert.Contains("about 7 will sell by then, leaving 53", c.Reason);
    }

    [Theory]
    [InlineData(40, 30, 20, 15)]    // 40 near their date in 20 days, 1 a day: 20 sell, half left: 20%
    [InlineData(40, 39, 20, 15)]    // 1.3 a day: 26 sell, 14 left (35%): 20%
    [InlineData(40, 51, 20, 15)]    // 1.7 a day: 34 sell, 6 left (15%): 15%
    public void The_clearance_grows_with_the_share_at_risk(int expiring, int sold30, int inDays, int lowStockAt)
    {
        var c = DiscountRules.Suggest(Signal(50, sold30, 0, expiring, inDays), Today, lowStockAt, 30)!;
        Assert.Equal(SuggestionKind.Expiring, c.Kind);
        Assert.Equal(sold30 switch { 30 => 20, 39 => 20, _ => 15 }, c.Percent);
    }

    [Fact]
    public void Expiring_stock_that_will_sell_or_is_too_close_gets_no_clearance()
    {
        Assert.Null(DiscountRules.Suggest(Signal(20, 60, 0, 20, 10), Today, 25, 30));     // 2 a day: all 20 sell in 10 days (and low stock)
        Assert.Null(DiscountRules.Suggest(Signal(20, 0, 0, 20, 3), Today, 25, 30));      // 3 days left: too late for a code
        Assert.Null(DiscountRules.Suggest(Signal(20, 0, 0, 4, 10), Today, 25, 30));      // fewer than 5 units
    }

    [Fact]
    public void Expiring_stock_is_cleared_even_when_low_but_low_stock_is_never_discounted_otherwise()
    {
        Assert.Equal(SuggestionKind.Expiring, DiscountRules.Suggest(Signal(8, 0, 0, 8, 10), Today, 10, 30)!.Kind);
        Assert.Null(DiscountRules.Suggest(Signal(8, 0, 20), Today, 10, 30));             // halved sales, but only 8 left
        Assert.Null(DiscountRules.Suggest(Signal(10, 0, 0), Today, 10, 30));             // none sold, but at the low-stock line
    }

    [Fact]
    public void Far_more_stock_than_sales_is_overstock()
    {
        var none = DiscountRules.Suggest(Signal(220, 0, 6), Today, 10, 30)!;
        Assert.Equal((SuggestionKind.Overstock, 15, 14, 30), (none.Kind, none.Percent, none.Days, none.MaxDays));
        Assert.Equal("220 in stock and none sold in the last 30 days.", none.Reason);
        var slow = DiscountRules.Suggest(Signal(120, 30, 30), Today, 10, 30)!;             // 1 a day: 120 days of stock: 10%
        Assert.Equal((SuggestionKind.Overstock, 10), (slow.Kind, slow.Percent));
        Assert.Contains("about 120 days of stock", slow.Reason);
        Assert.Null(DiscountRules.Suggest(Signal(25, 0, 0), Today, 10, 30));               // under 30 units isn't overstock
        Assert.Null(DiscountRules.Suggest(Signal(80, 30, 30), Today, 10, 30));             // 80 days: fine
    }

    [Fact]
    public void Halved_sales_get_a_small_nudge()
    {
        var c = DiscountRules.Suggest(Signal(35, 12, 30), Today, 10, 30)!;
        Assert.Equal((SuggestionKind.Slowing, 10, 7), (c.Kind, c.Percent, c.Days));
        Assert.Equal("12 sold in the last 30 days, down from 30 the 30 days before, with 35 in stock.", c.Reason);
        Assert.Null(DiscountRules.Suggest(Signal(35, 16, 30), Today, 10, 30));             // down, but not by half
        Assert.Null(DiscountRules.Suggest(Signal(25, 2, 8), Today, 10, 30));               // too few before to tell
        Assert.Null(DiscountRules.Suggest(Signal(18, 2, 30), Today, 10, 30));              // not more than twice the low-stock line
    }

    [Fact]
    public void The_maximum_caps_every_suggestion_and_the_AI_stays_near_the_rules()
    {
        Assert.Equal(12, DiscountRules.Suggest(Signal(200, 18, 20, 60, 12), Today, 10, 12)!.Percent);
        Assert.Equal((20, 30), DiscountRules.Band(25, 30));
        Assert.Equal((10, 20), DiscountRules.Band(15, 30));
        Assert.Equal((5, 15), DiscountRules.Band(10, 30));
        Assert.Equal((7, 12), DiscountRules.Band(12, 12));
    }

    [Fact]
    public void Codes_name_the_kind_and_the_product_and_never_repeat()
    {
        Assert.Equal("CLEAR-SALMON", DiscountRules.Code(SuggestionKind.Expiring, "Salmon Crunch Bites"));
        Assert.Equal("SAVE-PEANUT", DiscountRules.Code(SuggestionKind.Overstock, "Peanut Butter Pup Cookies"));
        Assert.Equal("TREAT-CHAMOMIL", DiscountRules.Code(SuggestionKind.Slowing, "Chamomile chews"));
        Assert.Equal("SAVE-BEEF", DiscountRules.Code(SuggestionKind.Overstock, "100% beef"));
        Assert.Equal("SAVE-NOW", DiscountRules.Code(SuggestionKind.Overstock, "100%"));
        Assert.Equal("SAVE-MINIMAL", DiscountRules.Code(SuggestionKind.Overstock, "The Minimal Snowboard"));   // a leading "The" is skipped
        Assert.Equal("SAVE-COLLECTI", DiscountRules.Code(SuggestionKind.Overstock, "The Collection Snowboard: Oxygen"));
        Assert.Equal("SAVE-THE", DiscountRules.Code(SuggestionKind.Overstock, "The"));                     // nothing else to use
        var taken = new HashSet<string>(["CLEAR-SALMON", "CLEAR-SALMON-2"], StringComparer.OrdinalIgnoreCase);
        Assert.Equal("CLEAR-SALMON-3", DiscountRules.UniqueCode("CLEAR-SALMON", taken));
        Assert.Equal("SAVE-PEANUT", DiscountRules.UniqueCode("SAVE-PEANUT", taken));
    }

    private static DiscountFacts Facts(DiscountCandidate c) =>
        new("Northpaw Treats", "pet treats", "", "INR", Signal(220, 4, 6), c, "SAVE-PEANUT", 30);

    [Fact]
    public void The_AIs_answer_is_held_to_the_rules_limits()
    {
        var f = Facts(new DiscountCandidate(SuggestionKind.Overstock, 15, 14, 30, "220 in stock."));
        var d = DiscountWriter.Parse("""{"percent": 40, "days": 60, "reason": "Plenty in stock.", "pitch": "Stock up on cookies!"}""", f)!;
        Assert.Equal((20, 30, "ai"), (d.Percent, d.Days, d.By));                         // 40 held to 15+5; 60 days to 30
        Assert.Equal("Stock up on cookies! Code: SAVE-PEANUT", d.Pitch);                  // the code is always in the line
        var low = DiscountWriter.Parse("""{"percent": "3%", "days": 1, "reason": "A nudge.", "pitch": "Use SAVE-PEANUT for 10% off."}""", f)!;
        Assert.Equal((10, 2, "Use SAVE-PEANUT for 10% off."), (low.Percent, low.Days, low.Pitch));
        Assert.Null(DiscountWriter.Parse("""{"percent": 12}""", f));                      // no words: the rules write it
        Assert.Null(DiscountWriter.Parse("not json", f));
    }

    [Fact]
    public void Without_AI_the_rules_word_it_and_no_customer_data_reaches_the_prompt()
    {
        var f = Facts(new DiscountCandidate(SuggestionKind.Overstock, 15, 14, 30, "220 in stock and 4 sold in the last 30 days."));
        var d = DiscountWriter.Rules(f);
        Assert.Equal((15, 14, "rules"), (d.Percent, d.Days, d.By));
        Assert.Equal("Stock up: 15% off Salmon Crunch Bites with code SAVE-PEANUT.", d.Pitch);
        var prompt = DiscountWriter.UserPrompt(f) + DiscountWriter.SystemPrompt(f);
        Assert.Contains("In stock: 220", prompt);
        Assert.Contains("from 10 to 20", prompt);
        Assert.DoesNotContain("@", prompt);
    }

    [Fact]
    public void A_failed_ai_call_gets_a_short_note_not_the_providers_error_body()
    {
        var busy = DiscountWriter.AiTrouble("Gemini answered 503: { \"error\": { \"code\": 503, \"message\": \"This model is currently experiencing high demand.\" } }");
        Assert.Equal("The AI was busy (503), so the rules wrote this. Find again later for AI wording.", busy);
        Assert.StartsWith("The AI's rate limit", DiscountWriter.AiTrouble("Gemini answered 429: {}"));
        Assert.Equal("AI error: Gemini answered 400", DiscountWriter.AiTrouble("Gemini answered 400: { \"error\": {} }"));
    }
}
