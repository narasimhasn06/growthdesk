using System.Net;
using System.Net.Http.Json;
using GrowthDesk.Shared.Security;

namespace GrowthDesk.Crm.Api.Voice;

/// Day 32: a recording by its Telegram file id. The tests replace it with a fake.
public interface IVoiceFiles
{
    Task<byte[]> GetAsync(string fileId, CancellationToken ct);
}

/// Through the Messaging service, which holds the bot's token.
public sealed class VoiceFiles(IHttpClientFactory http, IConfiguration config) : IVoiceFiles
{
    public const string HttpClientName = "voice-files";

    public async Task<byte[]> GetAsync(string fileId, CancellationToken ct)
    {
        var baseUrl = config["Messaging:BaseUrl"];
        var key = config[InternalKey.ConfigKey];
        if (string.IsNullOrWhiteSpace(baseUrl) || !InternalKey.IsUsable(key)) throw new VoiceException("The Messaging service isn't set up.", again: false);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/internal/telegram/file") { Content = JsonContent.Create(new { fileId }) };
            req.Headers.Add(InternalKey.Header, key);
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.NotFound) throw new VoiceException("Telegram no longer has the recording.", again: false);
            if (!res.IsSuccessStatusCode) throw new VoiceException("The recording could not be fetched from Telegram.");
            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length is > 0 and <= VoiceRules.MaxBytes ? bytes : throw new VoiceException("The recording is empty or too large.", again: false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new VoiceException("The recording could not be fetched from Telegram.");
        }
    }
}
