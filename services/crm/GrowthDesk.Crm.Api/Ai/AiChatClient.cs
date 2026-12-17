using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Scoring;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Api.Ai;

/// Day 8: the one way GrowthDesk talks to a language model (ADR 0001, decision 7). It implements
/// Microsoft.Extensions.AI's IChatClient over plain HTTP for Gemini (default) and Claude, so the rest of the code
/// depends only on IChatClient and a test can hand in a scripted client. Settings come from the "Ai" section
/// (AI_PROVIDER, GEMINI_API_KEY / ANTHROPIC_API_KEY, AI_MODEL). With no provider or no key it reports itself
/// as off through ChatClientMetadata (ProviderName empty) and every call throws InvalidOperationException.
/// Day 15: every answer carries the tokens it used (ChatResponse.Usage), and each request logs them with an estimated cost.
public sealed class GrowthDeskChatClient(IHttpClientFactory http, IOptions<AiOptions> options, ILogger<GrowthDeskChatClient> log) : IChatClient
{
    public const string HttpClientName = AiScoreExplainer.HttpClientName;

    private AiOptions O => options.Value;

    /// "Gemini", "Claude", or "" when AI is off.
    public string Provider => O.Provider.Trim() switch
    {
        var p when p.Equals("Gemini", StringComparison.OrdinalIgnoreCase) && O.GeminiApiKey.Length > 0 => "Gemini",
        var p when p.Equals("Claude", StringComparison.OrdinalIgnoreCase) && O.AnthropicApiKey.Length > 0 => "Claude",
        _ => "",
    };

    public string Model => O.Model.Length > 0 ? O.Model
        : Provider == "Claude" ? AiOptions.ClaudeDefault
        : Provider == "Gemini" ? AiOptions.GeminiDefault : "";

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var provider = Provider;
        if (provider.Length == 0) throw new InvalidOperationException("AI is off: set AI_PROVIDER and its API key in .env.");
        var list = messages.ToList();
        var system = string.Join("\n\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        var turns = list.Where(m => m.Role != ChatRole.System).ToList();
        var json = options?.ResponseFormat is ChatResponseFormatJson;
        var maxTokens = options?.MaxOutputTokens ?? 800;
        var temperature = options?.Temperature ?? 0.2f;

        var (text, usage) = provider == "Claude"
            ? await ClaudeAsync(system, turns, maxTokens, temperature, cancellationToken)
            : await GeminiAsync(system, turns, json, maxTokens, temperature, cancellationToken);
        if (usage is not null)
            log.LogInformation("AI request {Provider} {Model}: {In} tokens in, {Out} out, about ${Cost}", provider, Model,
                usage.InputTokenCount ?? 0, usage.OutputTokenCount ?? 0,
                AiCost.Usd(usage.InputTokenCount ?? 0, usage.OutputTokenCount ?? 0, provider, O).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture));
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text ?? "")) { ModelId = Model, Usage = usage };
    }

    /// No streaming is needed for short JSON answers: one update with the whole text.
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceKey is not null) return null;
        if (serviceType == typeof(ChatClientMetadata)) return new ChatClientMetadata(Provider, null, Model);
        return serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose() { }

    // ---- providers ----

    private async Task<(string? Text, UsageDetails? Usage)> GeminiAsync(string system, List<ChatMessage> turns, bool json, int maxTokens, float temperature,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(Model)}:generateContent");
        req.Headers.Add("x-goog-api-key", O.GeminiApiKey);
        // Room for the model's own thinking on top of the answer, so a long think never cuts the JSON short.
        var generationConfig = new Dictionary<string, object>
        {
            ["maxOutputTokens"] = Math.Max(maxTokens, 512) + 1024,
            ["temperature"] = temperature,
        };
        if (json) generationConfig["responseMimeType"] = "application/json";
        req.Content = JsonContent.Create(new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = turns.Select(t => new
            {
                role = t.Role == ChatRole.Assistant ? "model" : "user",
                parts = new[] { new { text = t.Text } },
            }).ToArray(),
            generationConfig,
        });
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Gemini answered {(int)res.StatusCode}: {Short(body)}");
        using var doc = JsonDocument.Parse(body);
        var usage = GeminiUsage(doc.RootElement);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0) return (null, usage);
        if (!candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)) return (null, usage);
        var sb = new StringBuilder();
        foreach (var p in parts.EnumerateArray())
            if (!(p.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                && p.TryGetProperty("text", out var t))
                sb.Append(t.GetString());
        return (sb.ToString(), usage);
    }

    private async Task<(string? Text, UsageDetails? Usage)> ClaudeAsync(string system, List<ChatMessage> turns, int maxTokens, float temperature,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", O.AnthropicApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = JsonContent.Create(new
        {
            model = Model,
            max_tokens = maxTokens,
            temperature,
            system,
            messages = turns.Select(t => new { role = t.Role == ChatRole.Assistant ? "assistant" : "user", content = t.Text }).ToArray(),
        });
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Claude answered {(int)res.StatusCode}: {Short(body)}");
        using var doc = JsonDocument.Parse(body);
        var usage = ClaudeUsage(doc.RootElement);
        if (!doc.RootElement.TryGetProperty("content", out var content)) return (null, usage);
        var sb = new StringBuilder();
        foreach (var block in content.EnumerateArray())
            if (block.TryGetProperty("type", out var type) && type.GetString() == "text" && block.TryGetProperty("text", out var t))
                sb.Append(t.GetString());
        return (sb.ToString(), usage);
    }

    /// Gemini's usageMetadata. Thinking tokens are billed as output, so they count as output here.
    internal static UsageDetails? GeminiUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var u) || u.ValueKind != JsonValueKind.Object) return null;
        long input = Num(u, "promptTokenCount"), output = Num(u, "candidatesTokenCount") + Num(u, "thoughtsTokenCount");
        return new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output };
    }

    /// Claude's usage block.
    internal static UsageDetails? ClaudeUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return null;
        long input = Num(u, "input_tokens"), output = Num(u, "output_tokens");
        return new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output };
    }

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static string Short(string body) => body.Length <= 200 ? body : body[..200];
}

/// Day 15: what an AI answer cost, in US dollars, from its tokens. Prices per million tokens come from Ai:InputUsdPerMillion and
/// Ai:OutputUsdPerMillion (AI_INPUT_USD_PER_MILLION / AI_OUTPUT_USD_PER_MILLION); left at 0 they default to the provider's
/// list price for the default model (Gemini Flash-Lite class, Claude Haiku class). An estimate for the dashboard, not a bill.
public static class AiCost
{
    public const decimal GeminiInput = 0.10m, GeminiOutput = 0.40m, ClaudeInput = 1.00m, ClaudeOutput = 5.00m;

    public static (decimal Input, decimal Output) Prices(string provider, AiOptions o)
    {
        var claude = provider.Equals("Claude", StringComparison.OrdinalIgnoreCase);
        return (o.InputUsdPerMillion > 0 ? o.InputUsdPerMillion : claude ? ClaudeInput : GeminiInput,
                o.OutputUsdPerMillion > 0 ? o.OutputUsdPerMillion : claude ? ClaudeOutput : GeminiOutput);
    }

    public static decimal Usd(long inputTokens, long outputTokens, string provider, AiOptions o)
    {
        var (pin, pout) = Prices(provider, o);
        return Math.Round((inputTokens * pin + outputTokens * pout) / 1_000_000m, 6);
    }
}
