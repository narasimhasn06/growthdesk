using System.Text.Json;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Scoring;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Api.Assistant;

/// By is "ai" or "rules"; Note says why the rules wrote it.
public sealed record Opening(string Text, string By, string? Note);

/// Day 31: the two or three lines on top of the briefing. The AI gets counts only (BriefingRules.Numbers) and its answer is
/// checked against them; when AI is off, busy, over its hourly cap or wrong, the rules write the lines.
public sealed class BriefingWriter(IChatClient chat, AiBudget budget, IOptions<AiOptions> options, ILogger<BriefingWriter> log)
{
    public async Task<Opening> WriteAsync(BriefingFacts f, CancellationToken ct)
    {
        Opening Rules(string? note) => new(BriefingRules.Opening(f), "rules", note is null ? null : CallAnalyzer.Cut(note, 200));
        if (f.Quiet) return Rules(null);
        if ((chat.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata)?.ProviderName is not { Length: > 0 }) return Rules("AI is off.");
        if (!budget.TryTake()) return Rules($"The hourly AI cap ({budget.Max} calls) was reached.");
        var numbers = BriefingRules.Numbers(f);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.Value.TimeoutSeconds * 3, 10, 60)));
            var response = await chat.GetResponseAsync(
                [new ChatMessage(ChatRole.System, SystemPrompt(f)), new ChatMessage(ChatRole.User, numbers)],
                new ChatOptions { ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = 400, Temperature = 0.3f }, timeout.Token);
            var text = Parse(response.Text);
            if (BriefingRules.Problem(text, numbers) is not { } problem) return new(text!, "ai", null);
            log.LogWarning("Briefing: {Problem} Rules used", problem);
            return Rules(problem);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            log.LogWarning("Briefing: the AI failed: {Reason}; rules used", ex.Message);
            return Rules(ex is OperationCanceledException ? "The AI took too long to answer." : $"AI error: {ex.Message}");
        }
    }

    private static string SystemPrompt(BriefingFacts f) =>
        $"You write the first lines of a morning briefing for the team of {f.Business}. " +
        "From the counts you are given, say what to do and in which order, in one to three short sentences, at most 45 words: " +
        "one sentence for each kind of thing that waits, and no more. Say only what the counts say: no reasons, no benefits, " +
        "no advice on how to do it, nothing about what the business sells. " +
        "A conversation that needs a person comes before everything else; then new leads without a message, then the call list. " +
        "Leave out what is zero. Use only the numbers given, exactly as they are; don't add, compare or estimate. " +
        "No greeting, no names, no links, no exclamation marks. Answer with one JSON object: {\"opening\": \"...\"}";

    internal static string? Parse(string? json)
    {
        var start = json?.IndexOf('{') ?? -1;
        var end = json?.LastIndexOf('}') ?? -1;
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(json![start..(end + 1)]);
            return doc.RootElement.TryGetProperty("opening", out var v) && v.ValueKind == JsonValueKind.String
                ? string.Join(' ', v.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : null;
        }
        catch (JsonException) { return null; }
    }
}
