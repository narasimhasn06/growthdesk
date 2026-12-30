using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GrowthDesk.Crm.Api.Content;

/// One spoken sentence of the video, with its time in milliseconds.
public sealed record ClipLine(int Start, int End, string Text);

/// The words of one clip and the sentences it runs over (numbers from 1, both included).
public sealed record ClipText(int From, int To, string Title, string Hook, string Caption, string Hashtags);

/// Day 34: short clips without a database or an AI: subtitles become sentences, and a clip is a run of whole sentences.
public static partial class ClipRules
{
    public const int MaxSubtitles = 400_000, MaxLines = 1500, MaxVideoSeconds = 3 * 3600;
    public const int MinSeconds = 15, MaxSeconds = 60, MaxPicks = 5, PassageGap = 700;   // PassageGap: milliseconds
    public const int MaxTitle = 100, MaxHook = 60, MaxCaption = 500, MaxWhy = 200, MaxVideoTitle = 160;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record Cue(int Start, int End, string Text);

    /// Reads .srt or .vtt. Lines is empty when Problem says why the file can't be used.
    public static (IReadOnlyList<ClipLine> Lines, string? Problem) Parse(string subtitles)
    {
        if (string.IsNullOrWhiteSpace(subtitles)) return ([], "The subtitle file is empty.");
        if (subtitles.Length > MaxSubtitles) return ([], $"The subtitle file has more than {MaxSubtitles / 1000} thousand characters.");
        var cues = Cues(subtitles);
        if (cues.Count == 0) return ([], "No subtitles with times were found. Choose an .srt or .vtt file.");
        if (cues[^1].End > MaxVideoSeconds * 1000L) return ([], "The video is longer than 3 hours.");
        var lines = Sentences(cues);
        // Automatic captions often have no full stops. Then nobody can tell where a sentence ends, and every cut would be a guess.
        if (cues.Count >= 4 && lines.Count * 8 < cues.Count || lines.Count == 1 && lines[0].End - lines[0].Start > MaxSeconds * 1000)
            return ([], "These subtitles have hardly any full stops, so it isn't clear where a sentence ends. Use subtitles with punctuation.");
        if (lines.Count > MaxLines) return ([], $"The subtitles have more than {MaxLines} sentences.");
        if (lines[^1].End - lines[0].Start < MinSeconds * 1000) return ([], $"The video is shorter than {MinSeconds} seconds.");
        return (lines, null);
    }

    private static List<Cue> Cues(string subtitles)
    {
        var cues = new List<Cue>();
        foreach (var block in BlankLine().Split(subtitles.ReplaceLineEndings("\n")))
        {
            var rows = block.Split('\n');
            var at = Array.FindIndex(rows, r => Times().IsMatch(r));
            if (at < 0) continue;   // the WEBVTT header, a note or a style
            var m = Times().Match(rows[at]);
            if (Ms(m, 1) is not { } start || Ms(m, 5) is not { } end || end <= start) continue;
            var text = Spaces().Replace(Markup().Replace(string.Join(' ', rows[(at + 1)..]), ""), " ").Replace("\0", "").Trim();
            if (text.Length == 0 || cues.Count > 0 && cues[^1].Text == text) continue;
            cues.Add(new(start, end, text));
        }
        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        return cues;
    }

    private static int? Ms(Match m, int g)
    {
        long N(int i) => m.Groups[i].Success && m.Groups[i].Length > 0 ? long.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        var ms = ((N(g) * 60 + N(g + 1)) * 60 + N(g + 2)) * 1000 + long.Parse(m.Groups[g + 3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
        return ms > 100L * 3600 * 1000 ? null : (int)ms;
    }

    /// A subtitle may hold half a sentence or two of them. The text is read as one string; a sentence that starts or ends inside a
    /// subtitle gets its share of that subtitle's time. The clip maker moves each cut to the real pause next to it.
    private static List<ClipLine> Sentences(List<Cue> cues)
    {
        var all = new StringBuilder();
        var from = new int[cues.Count];
        for (var i = 0; i < cues.Count; i++)
        {
            if (i > 0) all.Append(' ');
            from[i] = all.Length;
            all.Append(cues[i].Text);
        }
        var text = all.ToString();
        int CueAt(int pos)
        {
            var i = Array.BinarySearch(from, pos);
            return i >= 0 ? i : ~i - 1;
        }
        int Time(int pos, int cue) => cues[cue].Start + (int)Math.Round((double)(cues[cue].End - cues[cue].Start) * Math.Clamp(pos - from[cue], 0, cues[cue].Text.Length) / cues[cue].Text.Length);
        var lines = new List<ClipLine>();
        var begin = 0;
        foreach (var cut in SentenceEnd().Matches(text).Select(m => m.Index).Append(text.Length))
        {
            var sentence = text[begin..cut].Trim();
            if (sentence.Length > 0)
            {
                var first = begin + (text[begin..cut].Length - text[begin..cut].TrimStart().Length);
                var last = first + sentence.Length;
                var start = Time(first, CueAt(first));
                lines.Add(new(start, Math.Max(start + 1, Time(last, CueAt(last - 1))), sentence));
            }
            begin = cut;
        }
        return lines;
    }

    public static bool Exists(int from, int to, int lines) => from >= 1 && to >= from && to <= lines;
    public static double Seconds(IReadOnlyList<ClipLine> lines, int from, int to) => (lines[to - 1].End - lines[from - 1].Start) / 1000.0;
    public static string Spoken(IReadOnlyList<ClipLine> lines, int from, int to) => string.Join(' ', lines.Skip(from - 1).Take(to - from + 1).Select(l => l.Text));
    public static bool Overlap(int from, int to, int from2, int to2) => from <= to2 && from2 <= to;

    /// Where the clip is cut: for everybody.
    public static string? CutProblem(IReadOnlyList<ClipLine> lines, int from, int to)
    {
        if (!Exists(from, to, lines.Count)) return $"Choose sentences between 1 and {lines.Count}, the first before the last.";
        var s = Seconds(lines, from, to);
        return s < MinSeconds ? $"The clip lasts {Shown(s)} seconds; make it at least {MinSeconds}."
            : s > MaxSeconds ? $"The clip lasts {Shown(s)} seconds; make it at most {MaxSeconds}." : null;
    }

    /// The words, for everybody.
    public static string? ShapeProblem(ClipText t) =>
        t.Title.Length is 0 or > MaxTitle ? $"Give the clip a title of at most {MaxTitle} characters."
        : t.Hook.Length is 0 or > MaxHook ? $"Give the clip a hook of at most {MaxHook} characters: the words at the top of the picture."
        : t.Caption.Length is 0 or > MaxCaption ? $"Write a caption of at most {MaxCaption} characters." : null;

    /// Only for the AI: a clip that leans on what came before it makes no sense on its own.
    public static string? StartProblem(IReadOnlyList<ClipLine> lines, int from) =>
        Leaning().Match(lines[from - 1].Text) is { Success: true } m ? $"It starts with “{m.Value.TrimEnd(',')}”, which leans on the sentence before it." : null;

    /// Puts a nearly right cut right, which the AI often can't, because it counts seconds badly: drops a first sentence that leans on the one
    /// before it, shortens at the end, or adds a neighbour that belongs to the same passage (no gap in between). Null when that doesn't help.
    public static (int From, int To)? Repair(IReadOnlyList<ClipLine> lines, int from, int to, Func<int, bool> free)
    {
        if (!Exists(from, to, lines.Count)) return null;
        while (from < to && StartProblem(lines, from) is not null) from++;
        while (from < to && Seconds(lines, from, to) > MaxSeconds) to--;
        while (Seconds(lines, from, to) < MinSeconds)
        {
            if (to < lines.Count && free(to + 1) && lines[to].Start - lines[to - 1].End <= PassageGap) to++;
            else if (from > 1 && free(from - 1) && lines[from - 1].Start - lines[from - 2].End <= PassageGap) from--;
            else return null;
        }
        return CutProblem(lines, from, to) is null && StartProblem(lines, from) is null ? (from, to) : null;
    }

    /// A hook that only gives the first sentence again, shortened or not, tells the viewer nothing. A question is fine.
    public static bool RepeatsStart(string hook, string firstSentence)
    {
        if (hook.TrimEnd().EndsWith('?')) return false;
        var said = Word().Matches(firstSentence.ToLowerInvariant()).Select(m => m.Value).ToList();
        var at = 0;
        foreach (var word in Word().Matches(hook.ToLowerInvariant()).Select(m => m.Value))
        {
            var next = said.IndexOf(word, at);
            if (next < 0) return false;
            at = next + 1;
        }
        return true;
    }

    /// How many clips a video should give at least: one for each full minute, up to three.
    public static int Wanted(IReadOnlyList<ClipLine> lines) => Math.Clamp((lines[^1].End - lines[0].Start) / 60_000, 1, 3);

    /// Only for the AI's words: they may say no more than the clip does.
    public static string? WordsProblem(ClipText t, string spoken) => ShapeProblem(t)
        ?? ContentRules.ClaimProblem(string.Join('\n', t.Title, t.Hook, t.Caption, t.Hashtags), spoken, "what the clip says");

    private static string Shown(double s) => Math.Round(s, 1).ToString(CultureInfo.InvariantCulture);

    /// "Lots & recalls: who got it?" → "lots-recalls-who-got-it". Safe as a file name everywhere.
    public static string Slug(string title)
    {
        var s = NotFile().Replace(title.ToLowerInvariant(), "-").Trim('-');
        s = s.Length <= 50 ? s : s[..50].TrimEnd('-');
        return s.Length == 0 ? "clip" : s;
    }

    public static string Save(IReadOnlyList<ClipLine> lines) => JsonSerializer.Serialize(lines, Json);
    public static IReadOnlyList<ClipLine> Read(string transcript) => transcript.Length == 0 ? [] : JsonSerializer.Deserialize<List<ClipLine>>(transcript, Json) ?? [];

    [GeneratedRegex(@"\n[ \t]*\n")] private static partial Regex BlankLine();
    [GeneratedRegex(@"(?:(\d{1,3}):)?(\d{1,2}):(\d{2})[.,](\d{1,3})\s*-->\s*(?:(\d{1,3}):)?(\d{1,2}):(\d{2})[.,](\d{1,3})")] private static partial Regex Times();
    [GeneratedRegex(@"<[^>\n]{0,80}>|\{\\[^}\n]{0,80}\}")] private static partial Regex Markup();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    // a full stop, question or exclamation mark, then a space and something that can start a sentence; not after "e.g." or "Mr."
    [GeneratedRegex(@"(?<=[.!?…][""”’')\]]*)(?<!\b(?:e\.g|i\.e|Mr|Mrs|Ms|Dr|St|vs|No)\.)\s+(?=[""“‘'(\[]?[\p{Lu}\p{Nd}])")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"^(?:and|but|so|then|also|next|or|because|it|its|it's|this|that|that's|these|those|they|he|she|which|the (?:first|second|third|other|latter))\b,?", RegexOptions.IgnoreCase)]
    private static partial Regex Leaning();
    [GeneratedRegex(@"[\p{L}\p{Nd}]+")] private static partial Regex Word();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NotFile();
}
