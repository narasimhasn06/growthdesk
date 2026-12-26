using System.Runtime.CompilerServices;
using System.Text.Json;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Scoring;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Tests;

/// Day 15 hardening, no database: token usage and the cost estimate, why a call summary was written by the rules,
/// and "their call" in the send check's reason.
public sealed class HardeningRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Gemini_usage_counts_thinking_as_output()
    {
        using var doc = JsonDocument.Parse("""{"usageMetadata":{"promptTokenCount":1200,"candidatesTokenCount":300,"thoughtsTokenCount":200}}""");
        var u = GrowthDeskChatClient.GeminiUsage(doc.RootElement)!;
        Assert.Equal((1200L, 500L, 1700L), (u.InputTokenCount!.Value, u.OutputTokenCount!.Value, u.TotalTokenCount!.Value));
        using var none = JsonDocument.Parse("""{"candidates":[]}""");
        Assert.Null(GrowthDeskChatClient.GeminiUsage(none.RootElement));
    }

    [Fact]
    public void Claude_usage_is_read_from_its_usage_block()
    {
        using var doc = JsonDocument.Parse("""{"usage":{"input_tokens":900,"output_tokens":150}}""");
        var u = GrowthDeskChatClient.ClaudeUsage(doc.RootElement)!;
        Assert.Equal((900L, 150L), (u.InputTokenCount!.Value, u.OutputTokenCount!.Value));
    }

    [Fact]
    public void Cost_uses_the_provider_default_or_the_configured_price()
    {
        var o = new AiOptions();
        Assert.Equal(0.00136m, AiCost.Usd(1200, 400, "Gemini", o));          // 1200 x 0.30 + 400 x 2.50, per million
        Assert.Equal(0.00032m, AiCost.Usd(1200, 400, "Claude", o));          // 1200 x 0.10 + 400 x 0.50, per million
        var priced = new AiOptions { InputUsdPerMillion = 0.60m, OutputUsdPerMillion = 5.00m };
        Assert.Equal(0.00272m, AiCost.Usd(1200, 400, "Gemini", priced));
        // Day 27: the checker has its own list price, whatever was set for the main model
        Assert.Equal(0.0009m, AiCost.Usd(1200, 400, "Gemini", priced, AiOptions.GeminiChecker));
        Assert.Equal(0m, AiCost.Usd(0, 0, "Gemini", o));
    }

    private static CallFacts Facts(string transcript = "Caller: I'd like to sell my flat in the spring.") =>
        new("Harbourline Estates", "Property", "", "Asha", false, null, false, "The caller wants to sell.", "sell", "spring",
            transcript, ["Asha"]);

    private static CallAnalyzer Analyzer(IChatClient chat, int maxPerHour = 200)
    {
        var options = Options.Create(new AiOptions { MaxMessageCallsPerHour = maxPerHour });
        return new CallAnalyzer(chat, new AiBudget(options, TimeProvider.System), options, NullLogger<CallAnalyzer>.Instance);
    }

    [Fact]
    public async Task An_ai_summary_keeps_its_tokens_and_cost()
    {
        const string json = """
            {"summary":"Wants to sell in the spring.","actions":["Call back about selling"],"followUp":true,"interest":"Medium",
             "timeframe":"spring","subject":"Your call","email":"Hi {first_name}, thanks.","sms":"Hi {first_name}, thanks."}
            """;
        var a = await Analyzer(new UsageChatClient(json, 1500, 250)).AnalyseAsync(Facts(), CancellationToken.None);
        Assert.Equal("ai", a.By);
        Assert.Equal((1500, 250), (a.InputTokens, a.OutputTokens));
        Assert.Equal(0.001075m, a.CostUsd);                                     // 1500 x 0.30 + 250 x 2.50, per million
        Assert.Null(a.Note);
    }

    [Fact]
    public async Task A_rules_summary_says_why()
    {
        var off = await Analyzer(new ScriptedChatClient(provider: "")).AnalyseAsync(Facts(), CancellationToken.None);
        Assert.Equal(("rules", "AI is off: no AI provider and key are set."), (off.By, off.Note));

        var empty = await Analyzer(new ScriptedChatClient()).AnalyseAsync(Facts(transcript: ""), CancellationToken.None);
        Assert.StartsWith("No transcript", empty.Note);

        var capped = await Analyzer(new ScriptedChatClient(), maxPerHour: 0).AnalyseAsync(Facts(), CancellationToken.None);
        Assert.StartsWith("The hourly AI cap", capped.Note);

        var failed = await Analyzer(new ScriptedChatClient(answer: _ => "throw")).AnalyseAsync(Facts(), CancellationToken.None);
        Assert.Equal("rules", failed.By);
        Assert.StartsWith("AI error: Scripted failure", failed.Note);

        var junk = await Analyzer(new UsageChatClient("not json", 900, 40)).AnalyseAsync(Facts(), CancellationToken.None);
        Assert.Equal(("rules", 900, "The AI's answer wasn't usable JSON."), (junk.By, junk.InputTokens, junk.Note));   // tokens spent still count
    }

    [Fact]
    public void A_call_opens_the_reply_window_and_the_reason_says_so()
    {
        var d = SendPolicy.Decide(ConsentChannel.Sms, null, hasAddress: true, TimeZoneInfo.Utc, 8, 20, Now,
            lastInboundUtc: Now.AddMinutes(-40), inboundKind: "call");
        Assert.Equal(SendVerdict.Allowed, d.Verdict);
        Assert.StartsWith("Replying to their call from 40 minutes ago", d.Reason);

        var message = SendPolicy.Decide(ConsentChannel.Sms, null, hasAddress: true, TimeZoneInfo.Utc, 8, 20, Now, lastInboundUtc: Now.AddMinutes(-40));
        Assert.StartsWith("Replying to their SMS message", message.Reason);
    }

    [Theory]
    [InlineData("Hi Customer, thanks for calling.", "Hi Sam, thanks for calling.")]
    [InlineData("Hello customer, we'll call you.", "Hello Sam, we'll call you.")]
    [InlineData("Hi {first_name}, see you then.", "Hi Sam, see you then.")]
    [InlineData("Hi [customer], thanks.", "Hi Sam, thanks.")]
    [InlineData("Our customer service team will call.", "Our customer service team will call.")]
    public void A_greeting_to_the_customer_gets_their_name(string drafted, string expected) =>
        Assert.Equal(expected, CallAnalyzer.FillName(drafted, "Sam"));

    /// A model that answers with fixed text and reports the tokens it used.
    private sealed class UsageChatClient(string text, long input, long output) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
            {
                Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output },
            });

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var r = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("Gemini", null, "gemini-test") : null;

        public void Dispose() { }
    }
}
