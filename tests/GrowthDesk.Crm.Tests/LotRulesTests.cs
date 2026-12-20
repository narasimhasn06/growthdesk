using GrowthDesk.Crm.Api.Commerce;

namespace GrowthDesk.Crm.Tests;

/// Day 19: first-expiry-first allocation, giving units back, lot numbers, receiving checks and the recall message.
public sealed class LotRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    [Fact]
    public void Plan_takes_the_earliest_best_before_first_and_skips_expired_and_empty_lots()
    {
        var lots = new[]
        {
            new LotStock(A, 10, Today.AddDays(90), Today.AddDays(-2)),
            new LotStock(B, 3, Today.AddDays(10), Today.AddDays(-30)),
            new LotStock(C, 50, Today.AddDays(-1), Today.AddDays(-60)),   // past its date
        };
        Assert.Equal(new[] { (B, 3), (A, 2) }, LotRules.Plan(lots, 5, Today));
        Assert.Equal(new[] { (B, 3), (A, 10) }, LotRules.Plan(lots, 20, Today));   // runs short: 13 of 20
        Assert.Empty(LotRules.Plan(lots, 0, Today));
        // on the order's own day the expired lot was still good
        Assert.Equal(new[] { (C, 4) }, LotRules.Plan(lots, 4, Today.AddDays(-5)));
    }

    [Fact]
    public void Plan_puts_lots_without_a_date_last_and_breaks_ties_by_the_day_received()
    {
        var lots = new[]
        {
            new LotStock(A, 5, null, Today.AddDays(-90)),
            new LotStock(B, 5, Today.AddDays(30), Today.AddDays(-1)),
            new LotStock(C, 5, Today.AddDays(30), Today.AddDays(-9)),
            new LotStock(Guid.NewGuid(), 0, Today.AddDays(1), Today.AddDays(-9)),
        };
        Assert.Equal(new[] { C, B, A }, LotRules.Plan(lots, 15, Today).Select(p => p.LotId));
    }

    [Fact]
    public void Trim_gives_back_from_the_newest_allocation_first()
    {
        var t = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
        var held = new[] { new HeldUnits(A, 3, t), new HeldUnits(B, 2, t.AddMinutes(5)) };
        Assert.Equal(new[] { (B, 0), (A, 2) }, LotRules.Trim(held, 3));
        Assert.Equal(new[] { (B, 1) }, LotRules.Trim(held, 1));
        Assert.Empty(LotRules.Trim(held, 0));
        Assert.Equal(new[] { (B, 0), (A, 0) }, LotRules.Trim(held, 99));
    }

    [Theory]
    [InlineData(" np-sal 200 / b7 ", "NP-SAL-200-/-B7")]
    [InlineData("lot#42", "LOT42")]
    [InlineData("  ", null)]
    [InlineData("###", null)]
    public void Lot_numbers_are_cleaned(string raw, string? expected) => Assert.Equal(expected, LotRules.CleanCode(raw));

    [Fact]
    public void A_default_lot_number_is_the_sku_and_day_and_never_repeats()
    {
        var taken = new HashSet<string> { "NP-SAL-200-261220", "NP-SAL-200-261220-2" };
        Assert.Equal("NP-SAL-200-261219", LotRules.DefaultCode("np-sal-200", Today.AddDays(-1), taken.Contains));
        Assert.Equal("NP-SAL-200-261220-3", LotRules.DefaultCode("NP-SAL-200", Today, taken.Contains));
        Assert.Equal("LOT-261220", LotRules.DefaultCode(null, Today, taken.Contains));
        Assert.True(LotRules.DefaultCode(new string('X', 60), Today, _ => false).Length <= 40);
    }

    [Fact]
    public void Receiving_checks_the_quantity_and_the_dates()
    {
        Assert.Null(LotRules.Problem(10, Today, Today.AddDays(30), Today));
        Assert.Null(LotRules.Problem(10, Today.AddDays(-3), null, Today));
        Assert.Contains("Quantity", LotRules.Problem(0, Today, null, Today));
        Assert.Contains("Quantity", LotRules.Problem(null, Today, null, Today));
        Assert.Contains("Quantity", LotRules.Problem(LotRules.MaxQuantity + 1, Today, null, Today));
        Assert.Contains("hasn't come", LotRules.Problem(5, Today.AddDays(3), null, Today));
        Assert.Contains("five years", LotRules.Problem(5, Today.AddYears(-6), null, Today));
        Assert.Contains("Best before", LotRules.Problem(5, Today, Today.AddDays(-1), Today));
    }

    [Fact]
    public void A_lot_reads_as_recalled_expired_used_up_or_active()
    {
        Assert.Equal("Recalled", LotRules.State(LotStatus.Recalled, 5, Today.AddDays(-9), Today));
        Assert.Equal("Expired", LotRules.State(LotStatus.Active, 5, Today.AddDays(-1), Today));
        Assert.Equal("Used up", LotRules.State(LotStatus.Active, 0, Today.AddDays(9), Today));
        Assert.Equal("Active", LotRules.State(LotStatus.Active, 5, Today, Today));
        Assert.Equal("Active", LotRules.State(LotStatus.Active, 1, null, Today));
    }

    [Fact]
    public void The_recall_message_fills_its_fields()
    {
        var text = LotRules.Render(LotRules.DefaultMessage, "Cora", "Salmon Crunch Bites", "NP-SAL-200-261201", "#1001, #1004", Today);
        Assert.StartsWith("Hello Cora, we are recalling Salmon Crunch Bites, lot NP-SAL-200-261201, which was in your order #1001, #1004.", text);
        Assert.Equal("Hi there: 20 Dec 2026 {other}",
            LotRules.Render("Hi {first_name}: {best_before} {other}", " ", "p", "l", "o", Today));
        Assert.Equal("no date", LotRules.Render("{best_before}", "A", "p", "l", "o", null));
    }
}
