using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Scoring;
using Microsoft.Extensions.AI;

namespace GrowthDesk.Crm.Api.Voice;

/// A step didn't work, in words for the team. Again = another try may help.
public sealed class VoiceException(string message, bool again = true) : Exception(message)
{
    public bool Again => again;
}

/// Day 32: one AI call that listens to the recording and answers with the text and the task.
public sealed class VoiceReader(IChatClient chat, AiBudget budget)
{
    public async Task<Heard> ListenAsync(string business, byte[] audio, string mimeType, DateOnly spokenOn, CancellationToken ct)
    {
        if ((chat.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata)?.ProviderName is not { Length: > 0 })
            throw new VoiceException("AI is off, so nobody could listen to it.", again: false);
        if (!budget.TryTake()) throw new VoiceException($"The hourly AI cap ({budget.Max} calls) was reached.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var response = await chat.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, VoiceRules.Prompt(business, spokenOn)),
                    new ChatMessage(ChatRole.User, [new DataContent(audio, mimeType), new TextContent("Here is the voice note.")]),
                ],
                new ChatOptions { ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = 2000, Temperature = 0.1f }, timeout.Token);
            return VoiceRules.Read(response.Text, spokenOn) ?? throw new VoiceException("The AI's answer could not be read.");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new VoiceException(ex is OperationCanceledException ? "The AI took too long to listen." : "The AI could not listen to it.");
        }
    }
}
