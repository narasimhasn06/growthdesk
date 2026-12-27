using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using GrowthDesk.Gateway.Auth;
using GrowthDesk.Gateway.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Gateway.Connect;

public sealed record IssuedPair(string Access, string Refresh, int ExpiresIn, bool CanWrite);

/// The connections and their tokens: approve, swap a code or a refresh token, and turn an access token into the internal one.
public sealed class ConnectService(IdentityDb db, UserManager<AppUser> users, TokenService tokens, TimeProvider clock, ILogger<ConnectService> log)
{
    public const int MaxPerUser = 20;
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan AccessLife = TimeSpan.FromHours(1);
    public static readonly TimeSpan RefreshLife = TimeSpan.FromDays(30);
    public static readonly TimeSpan ConnectionLife = TimeSpan.FromDays(90);
    /// A refresh whose answer got lost is asked for again with the same token; within this time that isn't theft.
    public static readonly TimeSpan RetryGrace = TimeSpan.FromSeconds(60);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public IQueryable<McpConnection> Active(string userId)
    {
        var now = Now;
        return db.McpConnections.Where(c => c.UserId == userId && c.RevokedAt == null && c.ExpiresAt > now);
    }

    public async Task<(McpConnection Connection, string Code)> ApproveAsync(string userId, string workspace, bool canWrite, string clientId,
        string clientName, string redirectUri, string challenge, CancellationToken ct)
    {
        var now = Now;
        // The public demo login is shared: a cap that drops the longest unused one keeps it working for the next visitor
        var old = await Active(userId).OrderByDescending(c => c.LastUsedAt ?? c.CreatedAt).Skip(MaxPerUser - 1).ToListAsync(ct);
        foreach (var o in old) o.RevokedAt = now;
        var c = new McpConnection
        {
            UserId = userId, Workspace = workspace, CanWrite = canWrite, ClientId = clientId, ClientName = clientName,
            CreatedAt = now, ExpiresAt = now + ConnectionLife,
        };
        db.McpConnections.Add(c);
        var code = Add(c, McpTokenKind.Code, now + CodeLife);
        code.Row.RedirectUri = redirectUri;
        code.Row.CodeChallenge = challenge;
        await db.SaveChangesAsync(ct);
        return (c, code.Raw);
    }

    /// Null: the code is unknown, used, too old, for another client or address, or the verifier is wrong.
    public async Task<IssuedPair?> SwapCodeAsync(string? raw, string? clientId, string? redirectUri, string? verifier, CancellationToken ct)
    {
        if (await FindAsync(raw, McpTokenKind.Code, ct) is not { } found) return null;
        var (token, c) = found;
        if (c.ClientId != clientId || token.RedirectUri != redirectUri || !ConnectRules.Verifies(verifier, token.CodeChallenge)) return null;
        if (!await TakeAsync(token, ct))
        {
            await RevokeAsync(c, "a sign-in code was used twice", ct);
            return null;
        }
        return Live(c) && token.ExpiresAt > Now ? await IssueAsync(c, ct) : null;
    }

    public async Task<IssuedPair?> RefreshAsync(string? raw, string? clientId, CancellationToken ct)
    {
        if (await FindAsync(raw, McpTokenKind.Refresh, ct) is not { } found) return null;
        var (token, c) = found;
        if (c.ClientId != clientId || !Live(c) || token.ExpiresAt <= Now) return null;
        if (!await TakeAsync(token, ct))
        {
            var usedAt = await db.McpTokens.AsNoTracking().Where(t => t.Id == token.Id).Select(t => t.UsedAt).SingleAsync(ct);
            if (usedAt is null || Now - usedAt > RetryGrace)
            {
                await RevokeAsync(c, "an old refresh token came back", ct);
                return null;
            }
        }
        return await IssueAsync(c, ct);
    }

    /// The internal token for one call, or null when the access token is no good, the connection has ended or the user is locked out.
    public async Task<string?> InternalTokenAsync(string? raw, CancellationToken ct)
    {
        if (await FindAsync(raw, McpTokenKind.Access, ct) is not { } found) return null;
        var (token, c) = found;
        if (!Live(c) || token.ExpiresAt <= Now) return null;
        var user = await users.FindByIdAsync(c.UserId);
        if (user is null || await users.IsLockedOutAsync(user)) return null;
        var now = Now;
        if (c.LastUsedAt is null || now - c.LastUsedAt > TimeSpan.FromMinutes(1))
            await db.McpConnections.Where(x => x.Id == c.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastUsedAt, now), ct);
        return await tokens.ForConnectorAsync(user, c);
    }

    public async Task<McpConnection?> DisconnectAsync(string userId, Guid id, CancellationToken ct)
    {
        var c = await db.McpConnections.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId && x.RevokedAt == null, ct);
        if (c is null) return null;
        c.RevokedAt = Now;
        await db.SaveChangesAsync(ct);
        return c;
    }

    private bool Live(McpConnection c) => c.RevokedAt is null && c.ExpiresAt > Now;

    private async Task RevokeAsync(McpConnection c, string why, CancellationToken ct)
    {
        var now = Now;
        log.LogWarning("Connection {Connection} ended: {Why}", c.Id, why);
        await db.McpConnections.Where(x => x.Id == c.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.RevokedAt, now), ct);
    }

    /// True for the one caller that gets the token first, also when two come at the same moment.
    private async Task<bool> TakeAsync(McpToken token, CancellationToken ct)
    {
        var now = Now;
        return await db.McpTokens.Where(t => t.Id == token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.UsedAt, now), ct) == 1;
    }

    private async Task<(McpToken Token, McpConnection Connection)?> FindAsync(string? raw, McpTokenKind kind, CancellationToken ct)
    {
        if (raw is null || raw.Length is < 20 or > 100) return null;
        var hash = Hash(raw);
        var token = await db.McpTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash && t.Kind == kind, ct);
        if (token is null) return null;
        return (token, await db.McpConnections.AsNoTracking().FirstAsync(c => c.Id == token.ConnectionId, ct));
    }

    private async Task<IssuedPair> IssueAsync(McpConnection c, CancellationToken ct)
    {
        var now = Now;
        await db.McpTokens.Where(t => t.ConnectionId == c.Id && t.ExpiresAt < now).ExecuteDeleteAsync(ct);
        var refreshEnds = now + RefreshLife < c.ExpiresAt ? now + RefreshLife : c.ExpiresAt;
        var access = Add(c, McpTokenKind.Access, now + AccessLife);
        var refresh = Add(c, McpTokenKind.Refresh, refreshEnds);
        await db.SaveChangesAsync(ct);
        return new IssuedPair(access.Raw, refresh.Raw, (int)AccessLife.TotalSeconds, c.CanWrite);
    }

    private (string Raw, McpToken Row) Add(McpConnection c, McpTokenKind kind, DateTime ends)
    {
        var raw = "gdc_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var row = new McpToken { ConnectionId = c.Id, Kind = kind, TokenHash = Hash(raw), CreatedAt = Now, ExpiresAt = ends };
        db.McpTokens.Add(row);
        return (raw, row);
    }

    private static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
