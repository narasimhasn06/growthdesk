using GrowthDesk.Crm.Api.Commerce;

namespace GrowthDesk.Crm.Tests;

/// Day 20: rep codes, commission sums, who an order credits, the learned reorder rhythm, reorder states and alerts.
public sealed class WholesaleRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly Guid Riya = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Dev = Guid.Parse("00000000-0000-0000-0000-0000000000d1");

    [Theory]
    [InlineData("riya10", "RIYA10")]
    [InlineData(" dev_8 ", "DEV_8")]
    [InlineData("SPRING-24", "SPRING-24")]
    [InlineData("ab", null)]
    [InlineData("RIYA 10", null)]
    [InlineData("R!YA", null)]
    [InlineData("ABCDEFGHIJABCDEFGHIJABCDEFGHIJX", null)]
    public void Rep_codes_are_store_discount_codes(string raw, string? expected) => Assert.Equal(expected, WholesaleRules.CleanCode(raw));

    [Fact]
    public void Commission_rates_and_sums()
    {
        Assert.True(WholesaleRules.PercentValid(10m));
        Assert.True(WholesaleRules.PercentValid(0m));
        Assert.True(WholesaleRules.PercentValid(7.5m));
        Assert.True(WholesaleRules.PercentValid(50m));
        Assert.False(WholesaleRules.PercentValid(50.01m));
        Assert.False(WholesaleRules.PercentValid(-1m));
        Assert.False(WholesaleRules.PercentValid(10.555m));
        Assert.False(WholesaleRules.PercentValid(null));
        Assert.Equal(10.00m, WholesaleRules.Amount(100m, 10m));
        Assert.Equal(2.50m, WholesaleRules.Amount(33.33m, 7.5m));
        Assert.Equal(0m, WholesaleRules.Amount(-5m, 10m));   // refunded past the total
    }

    [Fact]
    public void A_rep_code_on_the_order_comes_before_the_account_rep()
    {
        var reps = new[] { new RepCode(Riya, "RIYA10"), new RepCode(Dev, "DEV8") };
        Assert.Equal(new Attribution(Dev, "code DEV8"), WholesaleRules.Attribute(["WELCOME10", "dev8"], reps, Riya));
        Assert.Equal(new Attribution(Riya, "account"), WholesaleRules.Attribute(["WELCOME10"], reps, Riya));
        Assert.Null(WholesaleRules.Attribute(["WELCOME10"], reps, null));
        Assert.Null(WholesaleRules.Attribute([], [new RepCode(Dev, "DEV8")], Riya));   // the account's rep is no longer active
    }

    [Fact]
    public void The_reorder_rhythm_is_learned_from_the_gaps_between_order_days()
    {
        var d = Today.AddDays(-60);
        Assert.Equal(14, WholesaleRules.LearnInterval([d, d.AddDays(14), d.AddDays(28)]));
        Assert.Equal(15, WholesaleRules.LearnInterval([d, d.AddDays(10), d.AddDays(30)]));         // two gaps: 10 and 20
        Assert.Equal(7, WholesaleRules.LearnInterval([d, d, d.AddDays(7)]));                       // two orders the same day count once
        Assert.Null(WholesaleRules.LearnInterval([d, d]));
        Assert.Null(WholesaleRules.LearnInterval([]));
        // only the last five gaps: an old 90-day gap no longer counts
        Assert.Equal(7, WholesaleRules.LearnInterval([d.AddDays(-90), d, d.AddDays(7), d.AddDays(14), d.AddDays(21), d.AddDays(28), d.AddDays(35)]));
    }

    [Fact]
    public void Where_an_account_stands()
    {
        Assert.Equal("No orders", WholesaleRules.Reorder([], null, Today).State);
        var one = WholesaleRules.Reorder([Today.AddDays(-5)], null, Today);
        Assert.Equal(("Learning", (DateOnly?)null), (one.State, one.DueOn));
        Assert.Equal("Ok", WholesaleRules.Reorder([Today.AddDays(-5)], 30, Today).State);
        Assert.Equal("Due soon", WholesaleRules.Reorder([Today.AddDays(-27)], 30, Today).State);
        Assert.Equal("Due today", WholesaleRules.Reorder([Today.AddDays(-30)], 30, Today).State);
        var late = WholesaleRules.Reorder([Today.AddDays(-44), Today.AddDays(-30), Today.AddDays(-16)], null, Today);
        Assert.Equal(("Overdue", 14, true, Today.AddDays(-2), -2), (late.State, late.EveryDays!.Value, late.Learned, late.DueOn!.Value, late.DaysLeft!.Value));
        // a rhythm set by hand wins over the learned one
        var set = WholesaleRules.Reorder([Today.AddDays(-44), Today.AddDays(-30), Today.AddDays(-16)], 30, Today);
        Assert.Equal(("Ok", false), (set.State, set.Learned));
    }

    [Fact]
    public void The_team_is_alerted_once_per_due_date()
    {
        var late = WholesaleRules.Reorder([Today.AddDays(-44), Today.AddDays(-30), Today.AddDays(-16)], null, Today);
        Assert.True(WholesaleRules.NeedsAlert(late, null));
        Assert.False(WholesaleRules.NeedsAlert(late, new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc)));   // alerted after it fell due
        Assert.True(WholesaleRules.NeedsAlert(late, new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc)));     // that was the last cycle
        Assert.False(WholesaleRules.NeedsAlert(WholesaleRules.Reorder([Today.AddDays(-5)], 30, Today), null));
    }

    [Fact]
    public void The_store_link_and_the_reminder()
    {
        Assert.Equal("https://northpaw-treats-demo.myshopify.com/discount/RIYA10?redirect=%2F",
            WholesaleRules.StoreLink("northpaw-treats-demo.myshopify.com/", "RIYA10"));
        Assert.StartsWith("Hello Meera, it has been 16 days since Harbour Pet Supplies's last order (#W1234).",
            WholesaleRules.Render(WholesaleRules.DefaultReminder, "Meera", "Harbour Pet Supplies", 16, "#W1234"));
        Assert.Equal("Hi there", WholesaleRules.Render("Hi {first_name}", " ", "b", 1, "o"));
    }
}
