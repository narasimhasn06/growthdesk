using System.Text;

namespace GrowthDesk.Crm.Api.Consent;

/// Opt-out keywords. A message that is only one of these (any case, spaces and punctuation around it ignored)
/// is an opt-out: the US carrier set (STOP, STOPALL, UNSUBSCRIBE, CANCEL, END, QUIT, OPTOUT, REVOKE), a few
/// common phrasings, and Arabic for Falcon's families. "Please don't stop" is not an opt-out; "Stop!" is.
public static class ConsentKeywords
{
    private static readonly HashSet<string> OptOut = new(StringComparer.Ordinal)
    {
        "stop", "stopall", "stop all", "unsubscribe", "cancel", "end", "quit", "optout", "opt out", "opt-out", "revoke",
        "remove me", "stop messages", "stop texting",
        "إيقاف", "ايقاف", "توقف", "قف", "إلغاء", "الغاء", "إلغاء الاشتراك", "الغاء الاشتراك",
    };

    public static IReadOnlyCollection<string> Words => OptOut;

    public static bool IsOptOut(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 60) return false;
        return OptOut.Contains(Normalize(text));
    }

    /// Lower case, punctuation and symbols (emoji included) dropped, spaces collapsed.
    internal static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch)) { space = sb.Length > 0; continue; }
            if ((char.IsPunctuation(ch) && ch != '-') || char.IsSymbol(ch) || char.IsSurrogate(ch) || ch == 'ـ') continue;
            if (space) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }
        return sb.ToString().Trim('-');
    }
}
