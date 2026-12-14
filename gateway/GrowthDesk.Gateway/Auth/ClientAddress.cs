using Microsoft.AspNetCore.Http;

namespace GrowthDesk.Gateway.Auth;

/// <summary>Which visitor a request counts against for the rate limits.</summary>
/// <remarks>
/// Behind Render the connection address is a rotating Cloudflare edge, and a visitor can put anything in
/// X-Forwarded-For. Checked on Day 17 against live traffic:
/// - Through Vercel, X-Vercel-Forwarded-For holds the visitor's address, set by Vercel even when the
///   visitor sends a forged X-Forwarded-For. CF-Connecting-IP is then one of Vercel's rotating servers.
/// - Straight to Render, CF-Connecting-IP is the visitor (Cloudflare sets it to whoever connected).
/// Locally there are no proxies, so the connection address is used.
/// </remarks>
public static class ClientAddress
{
    public static string For(HttpContext ctx, bool behindProxy)
    {
        if (behindProxy)
        {
            var viaVercel = First(ctx.Request.Headers["X-Vercel-Forwarded-For"].ToString());
            if (viaVercel is not null) return viaVercel;
            var direct = First(ctx.Request.Headers["CF-Connecting-IP"].ToString());
            if (direct is not null) return direct;
        }
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private static string? First(string header)
    {
        var first = header.Split(',', 2)[0].Trim();
        return first.Length is > 0 and <= 64 ? first : null;
    }
}
