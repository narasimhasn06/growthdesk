using System.Globalization;
using System.Text.Json;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Scoring;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 21: the words and figures of one suggestion. By is "ai" or "rules"; Note says why the rules wrote it, when they did.
public sealed record DiscountDraft(int Percent, int Days, string Reason, string Pitch, string By, string? Model = null, string? Note = null,
    int InputTokens = 0, int OutputTokens = 0, decimal? CostUsd = null);

/// Day 21: what the writer is told: the business, the product, the rules' candidate and the code.
public sealed record DiscountFacts(string Business, string Industry, string Tone, string Currency, ProductSignal Signal,
    DiscountCandidate Candidate, string Code, int MaxPercent);

/// Day 21: with AI on (and under the shared hourly cap) the model reads the numbers and writes the reason for the team and the
/// line for customers, and may move the percentage within DiscountRules.AiBand points of the rules' figure and shorten the run.
/// Its answer is clamped to those limits; when it fails or AI is off, the rules' own wording is kept. Only product names and
/// numbers go to the model: no customer data.
public sealed class DiscountWriter(IChatClient chat, AiBudget budget, IOptions<AiOptions> options, ILogger<DiscountWriter> log)
{
    private ChatClientMetadata? Meta => chat.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata;
    public bool Enabled => (Meta?.ProviderName ?? "").Length > 0;
    private string ModelName => $"{Meta?.ProviderName} {Meta?.DefaultModelId}".Trim();

    public async Task<DiscountDraft> WriteAsync(DiscountFacts f, CancellationToken ct)
    {
        var rules = Rules(f);
        if (!Enabled) return rules with { Note = "AI is off: no AI provider and key are set." };
        if (!budget.TryTake())
        {
            log.LogWarning("Discount suggestion written by rules: {Max} AI calls in the last hour", budget.Max);
            return rules with { Note = $"The hourly AI cap ({budget.Max} calls) was reached." };
        }
        UsageDetails? usage = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.Value.TimeoutSeconds * 3, 10, 90)));
            var response = await chat.GetResponseAsync(
                [new ChatMessage(ChatRole.System, SystemPrompt(f)), new ChatMessage(ChatRole.User, UserPrompt(f))],
                new ChatOptions { ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = 600, Temperature = 0.3f }, timeout.Token);
            usage = response.Usage;
            if (Parse(response.Text, f) is { } ai) return WithUsage(ai with { Model = CommerceRules.Cut(ModelName, 80) }, usage, null);
            log.LogWarning("Discount suggestion: the AI's answer wasn't usable JSON; rules used");
            return WithUsage(rules, usage, "The AI's answer wasn't usable JSON.");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            log.LogWarning("Discount suggestion: AI failed: {Reason}; rules used", ex.Message);
            return WithUsage(rules, usage, ex is OperationCanceledException ? "The AI took too long to answer." : AiTrouble(ex.Message));
        }
    }

    private DiscountDraft WithUsage(DiscountDraft d, UsageDetails? usage, string? note)
    {
        if (usage is null) return d with { Note = note ?? d.Note };
        int input = (int)Math.Min(usage.InputTokenCount ?? 0, int.MaxValue), output = (int)Math.Min(usage.OutputTokenCount ?? 0, int.MaxValue);
        return d with { InputTokens = input, OutputTokens = output, CostUsd = AiCost.Usd(input, output, Meta?.ProviderName ?? "", options.Value), Note = note ?? d.Note };
    }

    /// Without AI: the rules' percentage, days and reason, and a plain customer line.
    public static DiscountDraft Rules(DiscountFacts f) =>
        new(f.Candidate.Percent, f.Candidate.Days, f.Candidate.Reason,
            DiscountRules.Pitch(f.Candidate.Kind, f.Signal.Title, f.Candidate.Percent, f.Code), "rules");

    internal static string SystemPrompt(DiscountFacts f)
    {
        var (low, high) = DiscountRules.Band(f.Candidate.Percent, f.MaxPercent);
        return $"You help {f.Business}, a {f.Industry} business, decide on a discount code for one product. GrowthDesk's rules have " +
            $"suggested {f.Candidate.Percent}% off for {f.Candidate.Days} days. Answer with one JSON object and nothing else, with these keys:\n" +
            $"- \"percent\": a whole number from {low} to {high}: lower when the numbers suggest a small nudge is enough, higher when a lot " +
            "of stock is at risk\n" +
            $"- \"days\": a whole number from 2 to {f.Candidate.MaxDays}: how long the code should run\n" +
            "- \"reason\": why this discount, for the store's team, in at most 2 short sentences, using only the numbers given\n" +
            $"- \"pitch\": one line for customers (at most 140 characters) that names the product and includes the code {f.Code}\n" +
            "Don't invent numbers, health claims, deadlines or scarcity the facts don't show. Never tell customers the stock is expiring; " +
            "say \"while this batch lasts\" instead. " +
            (f.Tone.Length > 0 ? $"House style: {f.Tone}" : "");
    }

    internal static string UserPrompt(DiscountFacts f)
    {
        var s = f.Signal;
        var inv = CultureInfo.InvariantCulture;
        return string.Join("\n",
            $"Product: {s.Title.Replace("\n", " ")}",
            $"Price: {s.Price.ToString("0.00", inv)} {f.Currency}",
            $"In stock: {s.Stock}",
            $"Sold in the last 30 days: {s.Sold30}",
            $"Sold in the 30 days before: {s.SoldPrev30}",
            s.ExpiringUnits > 0 && s.BestBefore is { } bb
                ? $"Units with a best-before date within {DiscountRules.ExpiryWindowDays} days: {s.ExpiringUnits}, the soonest on {bb.ToString("yyyy-MM-dd", inv)}"
                : "No stock close to its best-before date",
            $"Why the rules suggest it: {f.Candidate.Kind}. {f.Candidate.Reason}",
            $"Code: {f.Code}");
    }

    internal static DiscountDraft? Parse(string? json, DiscountFacts f)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var start = json.IndexOf('{');
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(json[start..(end + 1)]);
            var r = doc.RootElement;
            var reason = Str(r, "reason");
            var pitch = Str(r, "pitch");
            if (reason is null || pitch is null) return null;
            var (low, high) = DiscountRules.Band(f.Candidate.Percent, f.MaxPercent);
            var percent = Math.Clamp(Int(r, "percent") ?? f.Candidate.Percent, low, high);
            var days = Math.Clamp(Int(r, "days") ?? f.Candidate.Days, 2, Math.Max(2, f.Candidate.MaxDays));
            pitch = CommerceRules.Cut(pitch, 160);
            if (!pitch.Contains(f.Code, StringComparison.OrdinalIgnoreCase)) pitch = CommerceRules.Cut($"{pitch} Code: {f.Code}", 200);
            return new DiscountDraft(percent, days, CommerceRules.Cut(reason, 400), pitch, "ai");
        }
        catch (JsonException) { return null; }
    }

    /// A short note for a failed AI call: providers answer with long JSON error bodies, which the card shouldn't show.
    internal static string AiTrouble(string message)
    {
        if (message.Contains("503") || message.Contains("overloaded", StringComparison.OrdinalIgnoreCase) || message.Contains("high demand", StringComparison.OrdinalIgnoreCase))
            return "The AI was busy (503), so the rules wrote this. Find again later for AI wording.";
        if (message.Contains("429") || message.Contains("quota", StringComparison.OrdinalIgnoreCase))
            return "The AI's rate limit or quota was reached (429), so the rules wrote this.";
        var first = message.Split(['{', '\n'], 2)[0].Trim().TrimEnd(':');
        return CommerceRules.Cut($"AI error: {(first.Length > 0 ? first : "the call failed")}", 160);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

    private static int? Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return (int)Math.Round(d);
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString()?.TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out var s))
            return (int)Math.Round(s);
        return null;
    }
}
