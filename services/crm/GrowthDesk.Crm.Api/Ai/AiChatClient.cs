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
public sealed class GrowthDeskChatClient(IHttpClientFactory http, IOptions<AiOptions> options) : IChatClient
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

        var text = provider == "Claude"
            ? await ClaudeAsync(system, turns, maxTokens, temperature, cancellationToken)
            : await GeminiAsync(system, turns, json, maxTokens, temperature, cancellationToken);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text ?? "")) { ModelId = Model };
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

    private async Task<string?> GeminiAsync(string system, List<ChatMessage> turns, bool json, int maxTokens, float temperature,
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
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0) return null;
        if (!candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)) return null;
        var sb = new StringBuilder();
        foreach (var p in parts.EnumerateArray())
            if (!(p.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                && p.TryGetProperty("text", out var t))
                sb.Append(t.GetString());
        return sb.ToString();
    }

    private async Task<string?> ClaudeAsync(string system, List<ChatMessage> turns, int maxTokens, float temperature,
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
        if (!doc.RootElement.TryGetProperty("content", out var content)) return null;
        var sb = new StringBuilder();
        foreach (var block in content.EnumerateArray())
            if (block.TryGetProperty("type", out var type) && type.GetString() == "text" && block.TryGetProperty("text", out var t))
                sb.Append(t.GetString());
        return sb.ToString();
    }

    private static string Short(string body) => body.Length <= 200 ? body : body[..200];
}
