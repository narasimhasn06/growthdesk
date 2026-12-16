using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Tests;

/// Day 12 missed-call rules, no database: the text, what to do with a call, and texting hours for the text-back.
public sealed class CallRulesTests
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private static readonly DateTime Night = new(2026, 12, 15, 23, 0, 0, DateTimeKind.Utc);   // 23:00 in London
    private static readonly DateTime Day = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    private static Workspace Ws(string forward = "", string text = "", bool on = true) =>
        new() { Name = "Harbourline Estates", MissedCallEnabled = on, MissedCallForwardTo = forward, MissedCallText = text };

    [Fact]
    public void A_missed_call_at_night_is_texted_when_texting_hours_open()
    {
        var d = SendPolicy.Decide(ConsentChannel.Sms, null, true, London, 8, 20, Night, Night.AddMinutes(-1), liveWindow: false, inboundKind: "call");
        Assert.Equal(SendVerdict.Deferred, d.Verdict);
        Assert.Equal(new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc), d.NotBeforeUtc);
        // the same reply to a message they just wrote would go at once
        Assert.Equal(SendVerdict.Allowed, SendPolicy.Decide(ConsentChannel.Sms, null, true, London, 8, 20, Night, Night.AddMinutes(-1)).Verdict);
    }

    [Fact]
    public void In_the_day_the_call_opens_the_reply_window_without_a_consent_record()
    {
        var d = SendPolicy.Decide(ConsentChannel.Sms, null, true, London, 8, 20, Day, Day.AddMinutes(-1), liveWindow: false, inboundKind: "call");
        Assert.Equal(SendVerdict.Allowed, d.Verdict);
        Assert.StartsWith("Replying to their call from 1 minute ago", d.Reason);
        Assert.Equal(SendVerdict.Blocked,
            SendPolicy.Decide(ConsentChannel.Sms, ConsentStatus.Withdrawn, true, London, 8, 20, Day, Day, liveWindow: false).Verdict);
    }

    [Fact]
    public void The_text_fills_in_the_name_and_the_business()
    {
        Assert.Equal("Hi Sam, sorry we missed your call to Harbourline Estates. How can we help? Reply here and we'll get straight back to you.",
            CallRules.Text(Ws(), "Sam"));
        Assert.StartsWith("Hi there, sorry", CallRules.Text(Ws(), "Unknown"));
        Assert.Equal("Sorry we missed you, Sam! Harbourline Estates", CallRules.Text(Ws(text: "Sorry we missed you, {first_name}! {workspace}"), "Sam"));
    }

    [Fact]
    public void A_call_rings_the_teams_phone_when_there_is_one()
    {
        var ring = CallRules.Plan(Ws(forward: "+447700900123"));
        Assert.Equal(("Ring", "+447700900123", 20), (ring.Action, ring.ForwardTo, ring.RingSeconds));
        var missed = CallRules.Plan(Ws());
        Assert.Equal(("Missed", "No phone to ring"), (missed.Action, missed.Reason));
        Assert.Contains("We'll send you a text message", missed.Say);
        Assert.Contains("try again later", CallRules.Plan(Ws(on: false)).Say);
    }

    [Theory]
    [InlineData("completed", CallOutcome.Answered)]
    [InlineData("answered", CallOutcome.Answered)]
    [InlineData("no-answer", CallOutcome.Missed)]
    [InlineData("busy", CallOutcome.Missed)]
    [InlineData(null, CallOutcome.Missed)]
    public void Only_a_call_someone_took_is_answered(string? status, CallOutcome expected) =>
        Assert.Equal(expected, CallRules.Outcome(status));
}
