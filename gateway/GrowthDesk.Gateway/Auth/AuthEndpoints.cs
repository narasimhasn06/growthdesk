using System.Security.Claims;
using GrowthDesk.Gateway.Data;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using Microsoft.AspNetCore.Identity;

namespace GrowthDesk.Gateway.Auth;

public sealed record LoginRequest(string Email, string Password);
public sealed record MfaRequest(string MfaToken, string? Code);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/login", async (LoginRequest req, UserManager<AppUser> users, SignInManager<AppUser> signIn,
            TokenService tokens, MfaTokens mfa, IAuditLog audit, ILoggerFactory logs, HttpResponse res) =>
        {
            var user = await users.FindByEmailAsync(req.Email ?? "");
            if (user is null)
            {
                await audit.WriteAsync("LoginFailed", "User", "unknown", "unknown email", userId: "anonymous");
                return Fail();
            }
            var result = await signIn.CheckPasswordSignInAsync(user, req.Password ?? "", lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                await audit.WriteAsync(result.IsLockedOut ? "LoginLocked" : "LoginFailed", "User", user.Id,
                    userId: user.Id, userEmail: user.Email);
                return Fail();
            }
            if (user.Email == IdentitySeeder.BreakGlassEmail)
            {
                logs.CreateLogger("GrowthDesk.Auth").LogWarning("Break-glass account passed the password step: {UserId}", user.Id);
                await audit.WriteAsync("BreakGlassUsed", "User", user.Id, userId: user.Id, userEmail: user.Email);
            }

            var roles = await users.GetRolesAsync(user);
            if (roles.Contains(Roles.Admin) || roles.Contains(Roles.Agent))
                return Results.Ok(new
                {
                    mfaRequired = user.TwoFactorEnabled,
                    mfaSetupRequired = !user.TwoFactorEnabled,
                    mfaToken = mfa.Create(user.Id)
                });

            return await SignInAsync(user, tokens, audit, res, "password");
        }).AllowAnonymous().RequireRateLimiting("login");

        auth.MapPost("/mfa/setup", async (MfaRequest req, UserManager<AppUser> users, MfaTokens mfa) =>
        {
            var user = mfa.Read(req.MfaToken) is { } id ? await users.FindByIdAsync(id) : null;
            if (user is null || user.TwoFactorEnabled) return Fail("This sign-in has expired. Start again.");

            var key = await users.GetAuthenticatorKeyAsync(user);
            if (string.IsNullOrEmpty(key))
            {
                await users.ResetAuthenticatorKeyAsync(user);
                key = await users.GetAuthenticatorKeyAsync(user);
            }
            var uri = $"otpauth://totp/GrowthDesk:{Uri.EscapeDataString(user.Email!)}?secret={key}&issuer=GrowthDesk&digits=6";
            return Results.Ok(new { sharedKey = key, authenticatorUri = uri });
        }).AllowAnonymous().RequireRateLimiting("login");

        auth.MapPost("/mfa/verify", async (MfaRequest req, UserManager<AppUser> users, MfaTokens mfa,
            TokenService tokens, IAuditLog audit, HttpResponse res) =>
        {
            var user = mfa.Read(req.MfaToken) is { } id ? await users.FindByIdAsync(id) : null;
            if (user is null || await users.IsLockedOutAsync(user))
                return Fail("This sign-in has expired or the account is locked. Start again.");

            var code = (req.Code ?? "").Trim();
            var digits = code.Replace(" ", "");
            var ok = digits.Length == 6 && digits.All(char.IsAsciiDigit)
                ? await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, digits)
                : user.TwoFactorEnabled && (await users.RedeemTwoFactorRecoveryCodeAsync(user, code)).Succeeded;
            if (!ok)
            {
                await users.AccessFailedAsync(user);   // counts towards the same lockout as wrong passwords
                await audit.WriteAsync("MfaFailed", "User", user.Id, userId: user.Id, userEmail: user.Email);
                return Fail("That code didn't work. Check the time on your phone is set automatically and try again.");
            }

            await users.ResetAccessFailedCountAsync(user);
            string[]? recoveryCodes = null;
            if (!user.TwoFactorEnabled)
            {
                await users.SetTwoFactorEnabledAsync(user, true);
                recoveryCodes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 8))?.ToArray();
                await audit.WriteAsync("MfaEnabled", "User", user.Id, userId: user.Id, userEmail: user.Email);
            }
            return await SignInAsync(user, tokens, audit, res, "password+mfa", recoveryCodes);
        }).AllowAnonymous().RequireRateLimiting("login");

        auth.MapPost("/refresh", async (HttpRequest req, HttpResponse res, UserManager<AppUser> users, TokenService tokens) =>
        {
            if (!req.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw)) return Results.Unauthorized();
            var stored = await tokens.FindAsync(raw);
            if (stored is null || stored.ExpiresAt <= DateTime.UtcNow) return Results.Unauthorized();
            if (stored.RevokedAt is not null)            // an old token came back: treat it as stolen
            {
                await tokens.RevokeAllAsync(stored.UserId);
                return Results.Unauthorized();
            }
            var user = await users.FindByIdAsync(stored.UserId);
            if (user is null || await users.IsLockedOutAsync(user)) return Results.Unauthorized();

            stored.RevokedAt = DateTime.UtcNow;           // rotate: saved together with the new token
            var t = await tokens.IssueAsync(user, stored.ExpiresAt);
            TokenService.SetCookie(res, t.RefreshToken, t.RefreshExpiresAt);
            return Results.Ok(new { t.AccessToken, t.ExpiresIn, t.User });
        }).AllowAnonymous();

        auth.MapPost("/logout", async (HttpRequest req, HttpResponse res, TokenService tokens, IAuditLog audit,
            UserManager<AppUser> users) =>
        {
            if (req.Cookies.TryGetValue(TokenService.RefreshCookie, out var raw) &&
                await tokens.FindAsync(raw) is { } stored)
            {
                await tokens.RevokeAllAsync(stored.UserId);   // signs this user out on every device
                var email = (await users.FindByIdAsync(stored.UserId))?.Email;
                await audit.WriteAsync("Logout", "User", stored.UserId, userId: stored.UserId, userEmail: email);
            }
            TokenService.ClearCookie(res);
            return Results.NoContent();
        }).AllowAnonymous();
        
        auth.MapGet("/me", (ClaimsPrincipal u) => Results.Ok(new
        {
            id = u.FindFirstValue("sub"), email = u.FindFirstValue("email"), name = u.FindFirstValue("name"),
            roles = u.FindAll("role").Select(c => c.Value)
        }));
    }

    private static async Task<IResult> SignInAsync(AppUser user, TokenService tokens, IAuditLog audit,
        HttpResponse res, string method, string[]? recoveryCodes = null)
    {
        var t = await tokens.IssueAsync(user);
        TokenService.SetCookie(res, t.RefreshToken, t.RefreshExpiresAt);
        await audit.WriteAsync("Login", "User", user.Id, method, userId: user.Id, userEmail: user.Email);
        return Results.Ok(new { t.AccessToken, t.ExpiresIn, t.User, recoveryCodes });
    }

    private static IResult Fail(string message = "Invalid email or password, or the account is locked.") =>
        Results.Problem(message, statusCode: StatusCodes.Status401Unauthorized);
}