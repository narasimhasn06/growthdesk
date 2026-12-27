using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GrowthDesk.Gateway.Connect;

/// Who may ask to be let in, and where the answer may go. Claude names itself by an address on claude.ai (a Client ID Metadata
/// Document). We don't fetch that document: only Claude is let in, and the two places it takes the answer are documented
/// (claude.com/docs/connectors/building/authentication). So there is no open registration, and no address from outside is called.
public static partial class ConnectRules
{
    public const string ReadScope = "crm.read";
    public const string WriteScope = "crm.write";

    /// "Claude", "Claude Code", or null for anyone else.
    public static string? ClientName(string? clientId)
    {
        if (clientId is null || clientId.Length > 300 || !Uri.TryCreate(clientId, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || u.UserInfo.Length > 0 || !IsClaudeHost(u.Host) || u.AbsolutePath.Length < 2) return null;
        return u.AbsolutePath.Contains("claude-code", StringComparison.OrdinalIgnoreCase) ? "Claude Code" : "Claude";
    }

    /// The Claude apps use one address. Claude Code runs on the user's computer and listens on a port that changes.
    public static bool RedirectAllowed(string? redirectUri)
    {
        if (redirectUri is null || redirectUri.Length > 200 || !Uri.TryCreate(redirectUri, UriKind.Absolute, out var u)) return false;
        if (u.UserInfo.Length > 0 || u.Query.Length > 0 || u.Fragment.Length > 0) return false;
        if (IsLoopback(u)) return u.AbsolutePath == "/callback";
        return u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && IsClaudeHost(u.Host) && u.AbsolutePath == "/api/mcp/auth_callback";
    }

    public static bool IsLoopback(Uri u) => u.Scheme == Uri.UriSchemeHttp && (u.Host is "localhost" or "127.0.0.1");

    private static bool IsClaudeHost(string host) => host is "claude.ai" or "claude.com";

    public static bool IsChallenge(string? s) => s is not null && ChallengePattern().IsMatch(s);
    public static bool IsSlug(string? s) => s is not null && SlugPattern().IsMatch(s);

    /// PKCE: whoever swaps the code must know the secret whose hash came with the request.
    public static bool Verifies(string? verifier, string? challenge)
    {
        if (verifier is null || verifier.Length is < 43 or > 128 || challenge is null) return false;
        var made = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(made), Encoding.ASCII.GetBytes(challenge));
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex ChallengePattern();
    [GeneratedRegex("^[a-z0-9-]{1,60}$")] private static partial Regex SlugPattern();
}
