using System.Text.Json;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Tests;

/// Day 14 rules, no database: ElevenLabs' webhook signature and payload, the rules-only call analysis, and the call list's
/// order.
public sealed class CallSummaryRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_signature_must_match_and_be_recent()
    {
        const string body = "{\"type\":\"post_call_transcription\"}", secret = "wsec_abc";
        var t = new DateTimeOffset(Now).ToUnixTimeSeconds().ToString();
        var header = $"t={t},v0={PostCallParser.Sign(t, body, secret)}";
        Assert.True(PostCallParser.SignatureValid(header, body, secret, Now));
        Assert.False(PostCallParser.SignatureValid(header, body + " ", secret, Now));              // body changed
        Assert.False(PostCallParser.SignatureValid(header, body, "wsec_other", Now));              // wrong secret
        Assert.False(PostCallParser.SignatureValid(header, body, secret, Now.AddHours(1)));        // replayed later
        Assert.False(PostCallParser.SignatureValid(null, body, secret, Now));
        Assert.False(PostCallParser.SignatureValid(header, body, "", Now));                       // no secret set: refuse all
    }

    [Fact]
    public void The_payload_gives_the_call_the_caller_and_the_transcript()
    {
        var pc = PostCallParser.Parse(Payload("conv_1", "07700 900641", withPhoneLine: false))!;
        Assert.Equal(("agent_x", "conv_1", 95), (pc.AgentId, pc.ConversationId, pc.DurationSeconds));
        Assert.Equal("07700 900641", pc.Phone);                        // from the booking tool's parameters
        Assert.Equal("Book Property Valuation", pc.Title);
        Assert.Equal("Asha", pc.Datum("caller_name"));
        Assert.Null(pc.Datum("timeline"));                             // "null" counts as not collected
        Assert.True(pc.Called("find_caller"));
        Assert.StartsWith("Agent: Hi, thanks for calling.\nCaller: I'd like a valuation.", pc.TranscriptText());

        var phoneLine = PostCallParser.Parse(Payload("conv_2", "07700 900641", withPhoneLine: true))!;
        Assert.Equal("+447700900999", phoneLine.Phone);                // a real phone call's own number wins
        Assert.Null(PostCallParser.Parse(JsonDocument.Parse("{\"type\":\"post_call_audio\",\"data\":{}}").RootElement));
    }

    [Theory]
    [InlineData("sell", "selling their property")]
    [InlineData("Buy", "buying a property")]
    [InlineData("mortgage", "a mortgage")]
    [InlineData("sell a flat", "sell a flat")]
    [InlineData("none", null)]
    [InlineData("", null)]
    public void Intent_words_read_as_phrases(string intent, string? phrase) =>
        Assert.Equal(phrase, CallAnalyzer.IntentPhrase(intent));

    [Fact]
    public void Without_ai_the_rules_write_a_follow_up_only_when_one_is_owed()
    {
        CallFacts Facts(bool booked, bool cancelled) => new("Harbourline Estates", "Property", "", "Asha", booked,
            booked ? "Thursday 17 December at 3pm" : null, cancelled, "The caller asked for a valuation. Then they chatted. Then they left.",
            "sell a flat", "within 2 weeks", "Caller: hi", ["Asha"]);
        var open = CallAnalyzer.Rules(Facts(false, false));
        Assert.True(open.FollowUp);
        Assert.Equal("The caller asked for a valuation. Then they chatted.", open.Summary);   // first two sentences
        Assert.Equal("Call back about sell a flat", Assert.Single(open.Actions));
        Assert.Equal(CallInterest.High, open.Interest);                                       // "within 2 weeks"
        Assert.StartsWith("Hi Asha, thanks for calling Harbourline Estates.", open.SmsBody);
        Assert.True(open.SmsBody.Length <= 320);

        var booked = CallAnalyzer.Rules(Facts(true, false));
        Assert.False(booked.FollowUp);
        Assert.Contains("Thursday 17 December at 3pm", booked.Actions[0]);

        Assert.Equal("Booking cancelled: offer a new time", Assert.Single(CallAnalyzer.Rules(Facts(false, true)).Actions));
    }

    [Theory]
    [InlineData("asap", 20)]
    [InlineData("within 2 weeks", 20)]
    [InlineData("next month", 20)]
    [InlineData("in 3 months", 10)]
    [InlineData("spring", 10)]
    [InlineData("within 6 months", 0)]
    [InlineData("12 months", 0)]
    [InlineData("not sure", 0)]
    [InlineData(null, 0)]
    public void Sooner_plans_weigh_more(string? timeframe, int weight) => Assert.Equal(weight, CallListRules.TimeframeWeight(timeframe));

    [Fact]
    public void The_call_list_puts_the_most_urgent_first()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), gone = Guid.NewGuid();
        var people = new Dictionary<Guid, CallListPerson>
        {
            [a] = new("Asha Patel", "+447700900641"), [b] = new("Ben Cole", null), [c] = new("Cara Lee", "+447700900643"),
        };
        var signals = new[]
        {
            new CallListSignal(a, CallListKind.CallBack, "Called the voice agent 1 hour ago: call back", Now.AddHours(-1), "asap", "Wants to sell", 15),
            new CallListSignal(b, CallListKind.WarmLead, "Warm lead: Flat", Now.AddDays(-3), null, "Flat"),
            new CallListSignal(c, CallListKind.MissedCall, "Missed call 2 days ago", Now.AddDays(-2), null, null),
            new CallListSignal(c, CallListKind.MissedCall, "Missed call 3 days ago", Now.AddDays(-3), null, null),   // same kind: once
            new CallListSignal(gone, CallListKind.HotLead, "Hot lead", Now, null, null),                             // opted out: not in people
        };
        var rows = CallListRules.Build(signals, people, new Dictionary<Guid, int> { [b] = 2 }, Now);
        Assert.Equal(new[] { "Asha Patel", "Cara Lee", "Ben Cole" }, rows.Select(r => r.Name));
        Assert.Equal(40 + 15 + 20 + 10, rows[0].Score);    // call back + keen + asap + within a day
        Assert.Equal(35, rows[1].Score);                   // one missed call, counted once
        Assert.Equal(15 + 10, rows[2].Score);              // warm lead + two messages this week
        Assert.StartsWith("☀️ Harbourline Estates: 3 to call today.\n1. Asha (85)", CallListRules.TelegramText("Harbourline Estates", rows, "https://x"));
        Assert.Contains("1. Asha Patel (+447700900641): score 85", CallListRules.EmailBody("Harbourline Estates", rows, "https://x"));
    }

    internal static JsonElement Payload(string conversation, string spokenPhone, bool withPhoneLine) => JsonDocument.Parse(JsonSerializer.Serialize(new
    {
        type = "post_call_transcription",
        event_timestamp = 1797426700,
        data = new
        {
            agent_id = "agent_x",
            conversation_id = conversation,
            status = "done",
            transcript = new object[]
            {
                new { role = "agent", message = "Hi, thanks for calling.", tool_calls = (object?)null },
                new { role = "user", message = "I'd like a valuation.", tool_calls = (object?)null },
                new
                {
                    role = "agent", message = "",
                    tool_calls = new[] { new { tool_name = "find_caller", params_as_json = $"{{\"phone\": \"{spokenPhone}\"}}" } },
                },
            },
            metadata = new
            {
                start_time_unix_secs = 1797426589, call_duration_secs = 95,
                phone_call = withPhoneLine ? new { external_number = "+447700900999" } : null,
            },
            analysis = new
            {
                call_successful = "success", call_summary_title = "Book Property Valuation",
                transcript_summary = "The caller asked for a valuation.",
                data_collection_results = new
                {
                    caller_name = new { value = "Asha" },
                    timeline = new { value = "null" },
                },
            },
        },
    })).RootElement;
}
