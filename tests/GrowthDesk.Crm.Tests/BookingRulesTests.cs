using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Tests;

/// Day 13 booking rules, no database: which times the diary offers, how a caller's day is read, how times are said.
/// 16 December 2026 is a Wednesday; London is on GMT (UTC) in December.
public sealed class BookingRulesTests
{
    private static readonly DateTime WedEight = new(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Wed = new(2026, 12, 16);

    private static Workspace Ws(int start = 9, int end = 17, int minutes = 60, int notice = 2, int[]? days = null) => new()
    {
        Name = "Harbourline Estates", TimeZone = "Europe/London", BookingTitle = "Property valuation", BookingMinutes = minutes,
        BookingStartHour = start, BookingEndHour = end, BookingNoticeHours = notice, BookingDays = BookingRules.DaysMask(days ?? [1, 2, 3, 4, 5, 6]),
    };

    private static DateTime Utc(int month, int day, int hour, int minute = 0, int year = 2026) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void The_first_free_times_respect_the_notice_period()
    {
        var slots = BookingRules.Free(Ws(), WedEight, [], null, null, 4);
        Assert.Equal(new[] { Utc(12, 16, 10), Utc(12, 16, 11), Utc(12, 16, 12), Utc(12, 16, 13) }, slots.Select(s => s.StartUtc));
        Assert.Equal("Wednesday 16 December at 10am", slots[0].When);
    }

    [Fact]
    public void A_booked_hour_is_not_offered_and_closed_days_offer_nothing()
    {
        var slots = BookingRules.Free(Ws(), WedEight, [(Utc(12, 16, 11), 60)], Wed, null, 10);
        Assert.DoesNotContain(Utc(12, 16, 11), slots.Select(s => s.StartUtc));
        Assert.Equal(16, slots[^1].Local.Hour);   // the last start ends at 17:00
        Assert.Empty(BookingRules.Free(Ws(), WedEight, [], new DateOnly(2026, 12, 20), null, 10));   // Sunday
        // a 90-minute booking at 10:30 blocks both the 10:00 and the 11:00 hour
        var around = BookingRules.Free(Ws(), WedEight, [(Utc(12, 16, 10, 30), 90)], Wed, null, 10).Select(s => s.Local.Hour).ToList();
        Assert.DoesNotContain(10, around);
        Assert.DoesNotContain(11, around);
        Assert.Contains(12, around);
    }

    [Fact]
    public void Part_of_day_narrows_the_times()
    {
        var afternoon = BookingRules.Free(Ws(), WedEight, [], Wed, "afternoon", 10);
        Assert.Equal(new[] { 12, 13, 14, 15, 16 }, afternoon.Select(s => s.Local.Hour));
        var morning = BookingRules.Free(Ws(), WedEight, [], Wed, "in the morning please", 10);
        Assert.Equal(new[] { 10, 11 }, morning.Select(s => s.Local.Hour));
    }

    [Fact]
    public void Only_the_diarys_own_times_can_be_booked()
    {
        var ws = Ws();
        Assert.Null(BookingRules.Problem(ws, Utc(12, 17, 10), WedEight));
        Assert.Contains("start times", BookingRules.Problem(ws, Utc(12, 17, 10, 30), WedEight));
        Assert.Contains("Sundays", BookingRules.Problem(ws, Utc(12, 20, 10), WedEight));
        Assert.Contains("notice", BookingRules.Problem(ws, Utc(12, 16, 9), WedEight));
        Assert.Contains("21 days", BookingRules.Problem(ws, Utc(12, 16, 10).AddDays(30), WedEight));
    }

    [Fact]
    public void The_hour_lost_when_the_clocks_go_forward_is_skipped()
    {
        // 28 March 2027: London goes from 01:00 GMT to 02:00 BST
        var ws = Ws(start: 0, end: 3, notice: 0, days: [0, 1, 2, 3, 4, 5, 6]);
        var slots = BookingRules.Free(ws, Utc(3, 27, 0, 0, 2027), [], new DateOnly(2027, 3, 28), null, 10);
        Assert.Equal(new[] { Utc(3, 28, 0, 0, 2027), Utc(3, 28, 1, 0, 2027) }, slots.Select(s => s.StartUtc));   // 00:00 GMT and 02:00 BST
        Assert.Equal("Sunday 28 March at 2am", slots[1].When);
    }

    [Theory]
    [InlineData("tomorrow", "2026-12-17")]
    [InlineData("Friday", "2026-12-18")]
    [InlineData("on friday afternoon", "2026-12-18")]
    [InlineData("wednesday", "2026-12-16")]
    [InlineData("next Wednesday", "2026-12-23")]
    [InlineData("next week", "2026-12-21")]
    [InlineData("17 December", "2026-12-17")]
    [InlineData("December 17th", "2026-12-17")]
    [InlineData("the 20th", "2026-12-20")]
    [InlineData("the 5th", "2027-01-05")]
    [InlineData("3rd of January", "2027-01-03")]
    [InlineData("2026-12-21", "2026-12-21")]
    [InlineData("21/12", "2026-12-21")]
    [InlineData("day after tomorrow", "2026-12-18")]
    public void A_callers_day_is_read(string said, string expected)
    {
        var (day, understood) = BookingRules.ParseDay(said, Wed);
        Assert.True(understood);
        Assert.Equal(DateOnly.Parse(expected), day);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("any time", true)]
    [InlineData("as soon as possible", true)]
    [InlineData("whenever suits", false)]
    [InlineData("31 February", false)]
    public void Any_day_or_not_understood(string said, bool understood)
    {
        var (day, ok) = BookingRules.ParseDay(said, Wed);
        Assert.Null(day);
        Assert.Equal(understood, ok);
    }

    [Fact]
    public void Times_are_said_the_british_way_and_grouped_by_day()
    {
        Assert.Equal("Thursday 17 December at 10am", BookingRules.Speak(new DateTime(2026, 12, 17, 10, 0, 0)));
        Assert.Equal("2:30pm", BookingRules.Clock(new DateTime(2026, 12, 17, 14, 30, 0)));
        Assert.Equal("12pm", BookingRules.Clock(new DateTime(2026, 12, 17, 12, 0, 0)));
        var slots = BookingRules.Free(Ws(), WedEight, [], null, null, 9);
        Assert.StartsWith("Wednesday 16 December: 10am, 11am, 12pm", BookingRules.SpeakList(slots));
        Assert.EndsWith("Thursday 17 December: 9am and 10am.", BookingRules.SpeakList(slots));
    }

    [Fact]
    public void Slot_ids_round_trip_and_the_texts_read_well()
    {
        var id = BookingRules.SlotId(Utc(12, 17, 10));
        Assert.Equal("2026-12-17T10:00Z", id);
        Assert.Equal(Utc(12, 17, 10), BookingRules.ParseSlotId(id));
        Assert.Null(BookingRules.ParseSlotId("tomorrow at ten"));
        Assert.Equal("Hi Priya, your property valuation with Harbourline Estates is booked for Thursday 17 December at 10am. " +
            "Reply here if you need to change it.", BookingRules.ConfirmText(Ws(), "Priya", "Property valuation", Utc(12, 17, 10)));
        Assert.StartsWith("Hi there, your property valuation", BookingRules.CancelText(Ws(), "Unknown", "Property valuation", Utc(12, 17, 10)));
    }
}
