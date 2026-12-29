using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Api.Voice;

/// ASANA_* in .env, Asana__* on Render.
public sealed class AsanaOptions
{
    public string AccessToken { get; set; } = "";            // a personal access token
    public string ProjectId { get; set; } = "";              // where the tasks go
    public string Workspace { get; set; } = "harbourline";   // the GrowthDesk workspace the voice notes belong to

    public bool Complete => !string.IsNullOrWhiteSpace(AccessToken) && !string.IsNullOrWhiteSpace(ProjectId);
}

public sealed record BoardTask(string Id, string? Url);

/// Day 32: the to-do list the voice notes go to. The tests replace it with a fake.
public interface ITaskBoard
{
    /// The workspace the voice notes belong to; null while the board isn't connected.
    string? Workspace { get; }
    Task<BoardTask> CreateAsync(string title, string notes, DateOnly? dueOn, CancellationToken ct);
    /// The task with this reference in its notes, made since then; for a try that may have been cut off after making it.
    Task<BoardTask?> FindAsync(string reference, DateTime since, CancellationToken ct);
}

/// Asana's REST API 1.0. The task goes to the project and to whoever owns the token.
public sealed class AsanaClient(IHttpClientFactory http, IOptions<AsanaOptions> options) : ITaskBoard
{
    public const string HttpClientName = "asana";
    private const string Api = "https://app.asana.com/api/1.0";
    private AsanaOptions O => options.Value;

    public string? Workspace => O.Complete ? O.Workspace.Trim().ToLowerInvariant() : null;

    public async Task<BoardTask> CreateAsync(string title, string notes, DateOnly? dueOn, CancellationToken ct)
    {
        var data = new Dictionary<string, object> { ["name"] = title, ["notes"] = notes, ["projects"] = new[] { O.ProjectId.Trim() }, ["assignee"] = "me" };
        if (dueOn is { } d) data["due_on"] = d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var answer = await SendAsync(HttpMethod.Post, "/tasks", new { data, options = new { fields = new[] { "permalink_url" } } }, ct);
        return Task(answer) ?? throw new VoiceException("Asana's answer had no task in it.");
    }

    public async Task<BoardTask?> FindAsync(string reference, DateTime since, CancellationToken ct)
    {
        var answer = await SendAsync(HttpMethod.Get, $"/tasks?project={Uri.EscapeDataString(O.ProjectId.Trim())}&modified_since={since:yyyy-MM-dd'T'HH:mm:ss'Z'}" +
            "&limit=100&opt_fields=notes,permalink_url", null, ct);
        return answer.ValueKind != JsonValueKind.Array ? null
            : answer.EnumerateArray().Where(t => Str(t, "notes")?.Contains(reference, StringComparison.Ordinal) == true).Select(Task).FirstOrDefault();
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, Api + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", O.AccessToken.Trim());
        if (body is not null) req.Content = JsonContent.Create(body);
        try
        {
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw res.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => new VoiceException("Asana refused the access token (ASANA_ACCESS_TOKEN).", again: false),
                    HttpStatusCode.Forbidden or HttpStatusCode.NotFound => new VoiceException("Asana can't find the project, or the token may not use it (ASANA_PROJECT_ID).", again: false),
                    HttpStatusCode.BadRequest => new VoiceException("Asana did not accept the task. Check ASANA_PROJECT_ID.", again: false),
                    _ => new VoiceException($"Asana answered {(int)res.StatusCode}."),
                };
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new VoiceException("Asana could not be reached.");
        }
    }

    private static BoardTask? Task(JsonElement t) => Str(t, "gid") is { Length: > 0 } id ? new(id, Str(t, "permalink_url")) : null;
    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
