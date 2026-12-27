using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GrowthDesk.Gateway.Connect;
using GrowthDesk.Gateway.Data;
using GrowthDesk.Shared.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GrowthDesk.Gateway.Auth;

public sealed record AuthUser(string Id, string Email, string Name, IList<string> Roles);
public sealed record IssuedTokens(string AccessToken, int ExpiresIn, string RefreshToken, DateTime RefreshExpiresAt, AuthUser User);

public sealed class TokenService(IOptions<JwtOptions> options, UserManager<AppUser> users, IdentityDb db, TimeProvider clock)
{
    public const string RefreshCookie = "cd_refresh";
    private readonly JwtOptions _jwt = options.Value;

    public async Task<IssuedTokens> IssueAsync(AppUser user, DateTime? sessionEndsAt = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var roles = await users.GetRolesAsync(user);
        var claims = new List<Claim>
        {
            new("sub", user.Id), new("email", user.Email!), new("name", user.DisplayName),
            new("jti", Guid.NewGuid().ToString())
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));

        var access = Sign(claims, now, _jwt.AccessTokenMinutes);

        var raw = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var refresh = new RefreshToken
        {
            UserId = user.Id, TokenHash = Hash(raw), CreatedAt = now,
            ExpiresAt = sessionEndsAt ?? now.AddHours(_jwt.RefreshTokenHours)   // a refresh never extends the session
        };
        db.RefreshTokens.Add(refresh);
        await db.SaveChangesAsync();

        return new IssuedTokens(access, _jwt.AccessTokenMinutes * 60, raw, refresh.ExpiresAt,
            new AuthUser(user.Id, user.Email!, user.DisplayName, roles));
    }

    /// Day 30: the token for one call from Claude. It stays between our own services. The name shows in the CRM who did it.
    public async Task<string> ForConnectorAsync(AppUser user, McpConnection c)
    {
        var claims = new List<Claim>
        {
            new("sub", user.Id), new("email", user.Email!), new("name", $"{user.DisplayName} ({c.ClientName})"),
            new("jti", Guid.NewGuid().ToString()), new(ConnectorClaims.Workspace, c.Workspace),
            new(ConnectorClaims.Access, c.CanWrite ? ConnectorClaims.Write : ConnectorClaims.Read), new(ConnectorClaims.Client, c.ClientName)
        };
        claims.AddRange((await users.GetRolesAsync(user)).Select(r => new Claim("role", r)));
        return Sign(claims, clock.GetUtcNow().UtcDateTime, 2);
    }

    private string Sign(List<Claim> claims, DateTime now, int minutes) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now, NotBefore = now, Expires = now.AddMinutes(minutes),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey)), SecurityAlgorithms.HmacSha256)
        });

    public Task<RefreshToken?> FindAsync(string raw)
    {
        var hash = Hash(raw);
        return db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash);
    }

    public Task RevokeAllAsync(string userId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
    }

    public static void SetCookie(HttpResponse res, string raw, DateTime expires) =>
        res.Cookies.Append(RefreshCookie, raw, new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/api/auth", Expires = expires
        });

    public static void ClearCookie(HttpResponse res) =>
        res.Cookies.Delete(RefreshCookie, new CookieOptions { Path = "/api/auth", Secure = true, SameSite = SameSiteMode.Strict });

    private static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}