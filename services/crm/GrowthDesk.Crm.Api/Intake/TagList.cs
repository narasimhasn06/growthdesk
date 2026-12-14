using System.Text;

namespace GrowthDesk.Crm.Api.Intake;

/// One spelling for tags everywhere: lower case, words joined by hyphens, only a-z 0-9 - : _,
/// at most 30 characters each and <see cref="Max"/> per contact. "First Time Buyer" becomes first-time-buyer.
public static class TagList
{
    public const int Max = 20;
    public const int MaxLength = 30;

    public static string? Clean(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var sb = new StringBuilder();
        var pendingDash = false;
        foreach (var ch in tag.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is ':' or '_')
            {
                if (pendingDash && sb.Length > 0) sb.Append('-');
                pendingDash = false;
                sb.Append(ch);
            }
            else if (ch is '-' or ' ' or '/' or '.' or '&') pendingDash = true;
            // anything else (emoji, quotes, accents) is dropped
            if (sb.Length >= MaxLength) break;
        }
        var clean = sb.ToString().Trim('-');
        return clean.Length == 0 ? null : clean;
    }

    /// Cleans, removes repeats and keeps the first <see cref="Max"/>, in order.
    public static List<string> Merge(params IEnumerable<string>?[] lists)
    {
        var result = new List<string>();
        foreach (var list in lists)
        {
            if (list is null) continue;
            foreach (var raw in list)
            {
                var t = Clean(raw);
                if (t is null || result.Contains(t)) continue;
                if (result.Count == Max) return result;
                result.Add(t);
            }
        }
        return result;
    }

    /// "buyer, mortgage; investor|vip" → [buyer, mortgage, investor, vip]
    public static IEnumerable<string> Split(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : text.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
