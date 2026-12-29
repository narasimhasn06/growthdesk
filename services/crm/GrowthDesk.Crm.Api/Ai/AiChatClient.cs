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
/// Day 27: ChatOptions.ModelId picks another model of the same provider for one call (the checker),
/// and ChatOptions.Reasoning with a low effort keeps a Gemini model from thinking for half a minute first.
/// Day 32: a message may carry a recording (DataContent) for Gemini. Claude takes no sound, so there it is refused.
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
        var temperature = options?.Temperature;   // left out of the request when the caller sets none
        var model = options?.ModelId is { Length: > 0 } asked ? asked : Model;
        var thinkLittle = options?.Reasoning?.Effort == ReasoningEffort.Low && TakesThinkingLevel(model);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var (text, usage) = provider == "Claude"
            ? await ClaudeAsync(model, system, turns, maxTokens, temperature, cancellationToken)
            : await GeminiAsync(model, system, turns, json, maxTokens, temperature, thinkLittle, cancellationToken);
        if (usage is not null)
            log.LogInformation("AI request {Provider} {Model}: {In} tokens in, {Out} out, {Ms} ms, about ${Cost}", provider, model,
                usage.InputTokenCount ?? 0, usage.OutputTokenCount ?? 0, clock.ElapsedMilliseconds,
                AiCost.Usd(usage.InputTokenCount ?? 0, usage.OutputTokenCount ?? 0, provider, O, model).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture));
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text ?? "")) { ModelId = model, Usage = usage };
    }

    /// Gemini 3 and later take a thinking level; earlier models answer 400 to it.
    internal static bool TakesThinkingLevel(string model) =>
        model.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)
        && !model.StartsWith("gemini-1", StringComparison.OrdinalIgnoreCase) && !model.StartsWith("gemini-2", StringComparison.OrdinalIgnoreCase);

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

    private async Task<(string? Text, UsageDetails? Usage)> GeminiAsync(string model, string system, List<ChatMessage> turns, bool json, int maxTokens, float? temperature,
        bool thinkLittle, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent");
        req.Headers.Add("x-goog-api-key", O.GeminiApiKey);
        // Room for the model's own thinking on top of the answer, so a long think never cuts the JSON short.
        var generationConfig = new Dictionary<string, object>
        {
            ["maxOutputTokens"] = Math.Max(maxTokens, 512) + 1024,
        };
        if (temperature is { } t0) generationConfig["temperature"] = t0;
        if (thinkLittle) generationConfig["thinkingConfig"] = new { thinkingLevel = "LOW" };
        if (json) generationConfig["responseMimeType"] = "application/json";
        req.Content = JsonContent.Create(new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = turns.Select(t => new
            {
                role = t.Role == ChatRole.Assistant ? "model" : "user",
                parts = GeminiParts(t),
            }).ToArray(),
            generationConfig,
        });
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Gemini answered {(int)res.StatusCode}: {Short(body)}", null, res.StatusCode);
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

    /// The message's recordings, then its text.
    internal static object[] GeminiParts(ChatMessage m) =>
    [
        .. m.Contents.OfType<DataContent>().Select(d => (object)new { inlineData = new { mimeType = d.MediaType, data = Convert.ToBase64String(d.Data.Span) } }),
        new { text = m.Text },
    ];

    private async Task<(string? Text, UsageDetails? Usage)> ClaudeAsync(string model, string system, List<ChatMessage> turns, int maxTokens, float? temperature,
        CancellationToken ct)
    {
        if (turns.Any(t => t.Contents.OfType<DataContent>().Any())) throw new InvalidOperationException("Claude can't listen to recordings: voice notes need Gemini.");
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", O.AnthropicApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        var request = new Dictionary<string, object>
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["system"] = system,
            ["messages"] = turns.Select(t => new { role = t.Role == ChatRole.Assistant ? "assistant" : "user", content = t.Text }).ToArray(),
        };
        if (temperature is { } t0) request["temperature"] = t0;
        req.Content = JsonContent.Create(request);
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Claude answered {(int)res.StatusCode}: {Short(body)}", null, res.StatusCode);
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

/// Day 27: tries a busy model again, as the Python agents do. 503 and 529 (Claude's "overloaded") pass within seconds;
/// a 429 is our own quota, so asking again wouldn't help. It sits on the "ai" HttpClient, so every AI call has it.
public sealed class BusyRetryHandler : DelegatingHandler
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);   // someone may be waiting for the answer
    private readonly TimeSpan[] waits;
    private readonly ILogger? log;

    public BusyRetryHandler(ILogger<BusyRetryHandler> log) : this([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)]) => this.log = log;
    internal BusyRetryHandler(TimeSpan[] waits) => this.waits = waits;

    public static bool IsBusy(System.Net.HttpStatusCode status) => (int)status is 503 or 529;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        foreach (var wait in waits)
        {
            var response = await base.SendAsync(request, ct);
            if (!IsBusy(response.StatusCode) || started.Elapsed > Patience) return response;
            log?.LogInformation("{Host} is busy ({Status}), trying again in {Seconds} s", request.RequestUri?.Host, (int)response.StatusCode, wait.TotalSeconds);
            response.Dispose();
            await Task.Delay(wait, ct);
        }
        return await base.SendAsync(request, ct);
    }
}

/// Day 15: what an AI answer cost, in US dollars, from its tokens. Day 27: the list prices are per model, because the checker
/// is a dearer one. Ai:InputUsdPerMillion and Ai:OutputUsdPerMillion (AI_INPUT_USD_PER_MILLION / AI_OUTPUT_USD_PER_MILLION)
/// replace the price of the main model only. An estimate for the dashboard, not a bill.
public static class AiCost
{
    // US dollars per million tokens, from the providers' price pages on 26 Dec 2026. gemini-3.6-flash is at its price from
    // 1 Jan 2027 (half of it until then).
    private static readonly Dictionary<string, (decimal Input, decimal Output)> List = new(StringComparer.OrdinalIgnoreCase)
    {
        [AiOptions.GeminiDefault] = (0.30m, 2.50m),
        [AiOptions.GeminiChecker] = (0.25m, 1.50m),
        ["gemini-3.6-flash"] = (1.50m, 7.50m),
        [AiOptions.ClaudeDefault] = (0.10m, 0.50m),
        [AiOptions.ClaudeChecker] = (2.00m, 10.00m),
    };

    public static (decimal Input, decimal Output) Prices(string provider, AiOptions o, string? model = null)
    {
        var fallback = provider.Equals("Claude", StringComparison.OrdinalIgnoreCase) ? AiOptions.ClaudeDefault : AiOptions.GeminiDefault;
        var main = o.Model.Length > 0 ? o.Model : fallback;
        model ??= main;
        var list = List.TryGetValue(model, out var known) ? known : List[fallback];   // a model we have no price for
        if (!model.Equals(main, StringComparison.OrdinalIgnoreCase)) return list;
        return (o.InputUsdPerMillion > 0 ? o.InputUsdPerMillion : list.Input, o.OutputUsdPerMillion > 0 ? o.OutputUsdPerMillion : list.Output);
    }

    public static decimal Usd(long inputTokens, long outputTokens, string provider, AiOptions o, string? model = null)
    {
        var (pin, pout) = Prices(provider, o, model);
        return Math.Round((inputTokens * pin + outputTokens * pout) / 1_000_000m, 6);
    }
}
