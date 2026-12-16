using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GrowthDesk.Crm.Api.Calls;

/// One turn of the call: who spoke ("agent" or "user"), what was said, and the tools the agent called in that turn.
public sealed record PostCallTurn(string Role, string Message, IReadOnlyList<PostCallTool> Tools);

public sealed record PostCallTool(string Name, string ParamsJson);

/// What GrowthDesk keeps from ElevenLabs' post_call_transcription webhook.
public sealed record PostCall(
    string AgentId, string ConversationId, DateTime? StartUtc, int? DurationSeconds, string? CallerNumber,
    string? Summary, string? Title, string? Result, IReadOnlyDictionary<string, string> Data, IReadOnlyList<PostCallTurn> Turns)
{
    /// The caller's number: the phone line's own (a real call), else the one the caller gave the booking tools, else
    /// the one the agent noted in its data collection. Null when nobody said a number.
    public string? Phone =>
        CallerNumber
        ?? Turns.SelectMany(t => t.Tools).Select(t => PostCallParser.Param(t.ParamsJson, "phone")).LastOrDefault(p => !string.IsNullOrWhiteSpace(p))
        ?? Datum("caller_phone");

    public string? FirstNameFromTools =>
        Turns.SelectMany(t => t.Tools).Where(t => t.Name == "book_valuation")
            .Select(t => PostCallParser.Param(t.ParamsJson, "first_name")).LastOrDefault(n => !string.IsNullOrWhiteSpace(n));

    public bool Called(string tool) => Turns.Any(t => t.Tools.Any(x => x.Name == tool));

    public string? Datum(string key) =>
        Data.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) && v is not ("null" or "None" or "unknown") ? v.Trim() : null;

    /// "Caller: …" / "Agent: …" lines, at most MaxChars.
    public string TranscriptText(int maxChars = 16000)
    {
        var sb = new StringBuilder();
        foreach (var t in Turns.Where(t => t.Message.Length > 0))
        {
            var line = $"{(t.Role == "user" ? "Caller" : "Agent")}: {t.Message}\n";
            if (sb.Length + line.Length > maxChars) { sb.Append('…'); break; }
            sb.Append(line);
        }
        return sb.ToString().TrimEnd();
    }
}

/// Day 14: reads ElevenLabs' post-call webhook. Pure, so the tests can check it without a database or the network.
public static class PostCallParser
{
    public const string SignatureHeader = "ElevenLabs-Signature";
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(30);

    /// The header is "t=<unix seconds>,v0=<hex HMAC-SHA256 of '{t}.{raw body}' with the webhook secret>". Old timestamps
    /// are refused, so a captured request can't be replayed later.
    public static bool SignatureValid(string? header, string body, string? secret, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(secret)) return false;
        string? t = null, v0 = null;
        foreach (var part in header.Split(','))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0].Trim() == "t") t = kv[1].Trim();
            else if (kv[0].Trim() == "v0") v0 = kv[1].Trim();
        }
        if (t is null || v0 is null || !long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var unix)) return false;
        var at = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
        if ((nowUtc - at).Duration() > Tolerance) return false;
        var expected = Sign(t, body, secret);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(v0.ToLowerInvariant()));
    }

    public static string Sign(string timestamp, string body, string secret) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}")));

    /// Null when this isn't a post_call_transcription for an agent conversation.
    public static PostCall? Parse(JsonElement root)
    {
        if (Str(root, "type") != "post_call_transcription" || !root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object)
            return null;
        var agent = Str(d, "agent_id");
        var conversation = Str(d, "conversation_id");
        if (string.IsNullOrWhiteSpace(agent) || string.IsNullOrWhiteSpace(conversation)) return null;

        DateTime? start = null;
        int? duration = null;
        string? caller = null;
        if (d.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            if (m.TryGetProperty("start_time_unix_secs", out var s) && s.TryGetInt64(out var unix))
                start = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
            if (m.TryGetProperty("call_duration_secs", out var cd) && cd.TryGetInt32(out var secs)) duration = secs;
            if (m.TryGetProperty("phone_call", out var pc) && pc.ValueKind == JsonValueKind.Object)
                caller = Str(pc, "external_number");
        }

        string? summary = null, title = null, result = null;
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (d.TryGetProperty("analysis", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            summary = Str(a, "transcript_summary");
            title = Str(a, "call_summary_title");
            result = Str(a, "call_successful");
            if (a.TryGetProperty("data_collection_results", out var dc) && dc.ValueKind == JsonValueKind.Object)
                foreach (var f in dc.EnumerateObject())
                    if (f.Value.ValueKind == JsonValueKind.Object && f.Value.TryGetProperty("value", out var v) && v.ValueKind != JsonValueKind.Null)
                        data[f.Name] = v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText();
        }

        var turns = new List<PostCallTurn>();
        if (d.TryGetProperty("transcript", out var tr) && tr.ValueKind == JsonValueKind.Array)
            foreach (var turn in tr.EnumerateArray())
            {
                var tools = new List<PostCallTool>();
                if (turn.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
                    foreach (var call in tc.EnumerateArray())
                        if (Str(call, "tool_name") is { Length: > 0 } name)
                            tools.Add(new PostCallTool(name, Str(call, "params_as_json") ?? "{}"));
                turns.Add(new PostCallTurn(Str(turn, "role") ?? "agent", (Str(turn, "message") ?? "").Trim(), tools));
            }

        return new PostCall(agent.Trim(), conversation.Trim(), start, duration, caller, summary?.Trim(), title?.Trim(), result?.Trim(),
            data, turns);
    }

    public static string? Param(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
                && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
