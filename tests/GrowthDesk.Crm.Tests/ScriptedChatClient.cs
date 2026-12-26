using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace GrowthDesk.Crm.Tests;

/// Day 8: a stand-in for Gemini or Claude. It answers with fixed JSON chosen by words in the prompt, and keeps every
/// prompt it was sent, so tests can check what would have left the building (masked personal data).
public sealed class ScriptedChatClient(string provider = "Scripted", Func<string, string>? answer = null) : IChatClient
{
    public ConcurrentQueue<string> Prompts { get; } = new();

    /// Day 27: the model each prompt asked for; "" is the main one. The checker asks for another.
    public ConcurrentQueue<string> Models { get; } = new();
    public static bool IsCheck(string prompt) => prompt.StartsWith("<proof>", StringComparison.Ordinal);
    public const string NothingWrong = """{"problems":[]}""";

    public const string Booking = """
        {"category":"Booking","urgency":"Normal","mood":"Positive","needsHuman":false,"humanReason":null,
         "summary":"The customer wants a valuation on Saturday.",
         "reply":"Hi [customer], thanks for getting in touch. The team will check Saturday and come back to you shortly."}
        """;

    public const string Angry = """
        {"category":"Complaint","urgency":"High","mood":"Angry","needsHuman":true,
         "humanReason":"The customer is angry about a missed call back.",
         "summary":"The customer is angry that nobody called back.","reply":null}
        """;

    public const string WithLink = """
        {"category":"Question","urgency":"Normal","mood":"Neutral","needsHuman":false,"humanReason":null,
         "summary":"The customer asked for the listing link.","reply":"Hi [customer], here it is: https://example.com/listing"}
        """;

    public static string Default(string prompt) =>
        IsCheck(prompt) ? NothingWrong
        : prompt.Contains("furious", StringComparison.OrdinalIgnoreCase) ? Angry
        : prompt.Contains("send me the link", StringComparison.OrdinalIgnoreCase) ? WithLink
        : Booking;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var user = string.Join("\n", messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
        Prompts.Enqueue(user);
        Models.Enqueue(options?.ModelId ?? "");
        var text = (answer ?? Default)(user);
        if (text == "throw") throw new HttpRequestException("Scripted failure");
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata(provider, null, "script-1") : null;

    public void Dispose() { }
}
