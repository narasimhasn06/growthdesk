using System.Security.Claims;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Gateway.Connect;

public sealed record ConnectRequest(string? ClientId, string? RedirectUri, string? ResponseType, string? CodeChallenge,
    string? CodeChallengeMethod, string? State, string? Resource);
/// Local: the answer goes to a program on this computer (Claude Code), so the page adds a warning.
public sealed record ConnectAsk(string ClientName, string AnswerGoesTo, bool Local);
public sealed record ConnectAnswer(ConnectRequest? Request, string? Workspace, bool CanWrite, bool Allow);
public sealed record ConnectionView(Guid Id, string ClientName, string Workspace, bool CanWrite, DateTime CreatedAt, DateTime ExpiresAt, DateTime? LastUsedAt);

/// Day 30: OAuth 2.1 for Claude, as claude.com/docs/connectors/building/authentication asks for it. Claude opens /connect on the
/// web app; the signed-in user picks a workspace and what Claude may do; Claude swaps the code for its tokens here.
public static class ConnectEndpoints
{
    public const string McpPath = "/api/mcp";
    public const string MetadataPath = "/.well-known/oauth-protected-resource" + McpPath;

    /// The site as people and Claude see it. The token's address must match it to the letter.
    public static string PublicUrl(IConfiguration config) =>
        (config["Mcp:PublicUrl"] ?? config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');

    public static void MapConnectEndpoints(this WebApplication app)
    {
        var site = PublicUrl(app.Configuration);

        // ---- what Claude reads first ----
        var resource = new
        {
            resource = site + McpPath, resource_name = "GrowthDesk", authorization_servers = new[] { site },
            scopes_supported = new[] { ConnectRules.ReadScope, ConnectRules.WriteScope }, bearer_methods_supported = new[] { "header" },
        };
        app.MapGet(MetadataPath, () => Results.Json(resource)).AllowAnonymous();
        app.MapGet("/.well-known/oauth-protected-resource", () => Results.Json(resource)).AllowAnonymous();
        app.MapGet("/.well-known/oauth-authorization-server", () => Results.Json(new
        {
            issuer = site,
            authorization_endpoint = site + "/connect",
            token_endpoint = site + "/api/oauth/token",
            response_types_supported = new[] { "code" },
            grant_types_supported = new[] { "authorization_code", "refresh_token" },
            code_challenge_methods_supported = new[] { "S256" },
            token_endpoint_auth_methods_supported = new[] { "none" },
            client_id_metadata_document_supported = true,
            scopes_supported = new[] { ConnectRules.ReadScope, ConnectRules.WriteScope, "offline_access" },
        })).AllowAnonymous();

        var oauth = app.MapGroup("/api/oauth");

        // ---- the consent page, for the signed-in user ----
        oauth.MapPost("/request", (ConnectRequest req) => Check(req, site) is { } wrong
            ? Results.Problem(wrong, statusCode: StatusCodes.Status400BadRequest)
            : Results.Ok(new ConnectAsk(ConnectRules.ClientName(req.ClientId)!, new Uri(req.RedirectUri!).Host, ConnectRules.IsLoopback(new Uri(req.RedirectUri!)))));

        oauth.MapPost("/answer", async (ConnectAnswer body, ClaimsPrincipal user, ConnectService connect, IAuditLog audit, CancellationToken ct) =>
        {
            if (body.Request is not { } req || Check(req, site) is not null)
                return Results.Problem("This request to connect isn't valid. Start again in Claude.", statusCode: StatusCodes.Status400BadRequest);
            var back = new Dictionary<string, string?>();
            if (!string.IsNullOrEmpty(req.State)) back["state"] = req.State;
            if (!body.Allow)
            {
                back["error"] = "access_denied";
                return Results.Ok(new { redirectTo = QueryHelpers.AddQueryString(req.RedirectUri!, back) });
            }
            if (!ConnectRules.IsSlug(body.Workspace)) return Results.Problem("Choose a workspace.", statusCode: StatusCodes.Status400BadRequest);
            // The CRM decides on every call what this user may do; a read-only account can't even ask for more
            var canWrite = body.CanWrite && (user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Agent));
            var (c, code) = await connect.ApproveAsync(user.FindFirstValue("sub")!, body.Workspace!, canWrite, req.ClientId!,
                ConnectRules.ClientName(req.ClientId)!, req.RedirectUri!, req.CodeChallenge!, ct);
            await audit.WriteAsync("ConnectorAllowed", "Connection", c.Id.ToString(),
                $"ws={c.Workspace}; {c.ClientName}, {(c.CanWrite ? "read and write" : "read only")}");
            back["code"] = code;
            return Results.Ok(new { redirectTo = QueryHelpers.AddQueryString(req.RedirectUri!, back) });
        });

        oauth.MapGet("/connections", async (ClaimsPrincipal user, ConnectService connect, CancellationToken ct) =>
            Results.Ok(await connect.Active(user.FindFirstValue("sub")!).AsNoTracking().OrderByDescending(c => c.CreatedAt)
                .Select(c => new ConnectionView(c.Id, c.ClientName, c.Workspace, c.CanWrite, c.CreatedAt, c.ExpiresAt, c.LastUsedAt)).ToListAsync(ct)));

        oauth.MapDelete("/connections/{id:guid}", async (Guid id, ClaimsPrincipal user, ConnectService connect, IAuditLog audit, CancellationToken ct) =>
        {
            if (await connect.DisconnectAsync(user.FindFirstValue("sub")!, id, ct) is not { } c)
                return Results.Problem("Connection not found.", statusCode: StatusCodes.Status404NotFound);
            await audit.WriteAsync("ConnectorRemoved", "Connection", id.ToString(), $"ws={c.Workspace}; {c.ClientName}");
            return Results.NoContent();
        });

        // ---- Claude's own calls: a form, and errors in the words of RFC 6749 ----
        oauth.MapPost("/token", async (HttpRequest http, ConnectService connect, CancellationToken ct) =>
        {
            if (!http.HasFormContentType) return Error("invalid_request", "Send a form.");
            var form = await http.ReadFormAsync(ct);
            string? F(string name) => form.TryGetValue(name, out var v) && v.Count == 1 ? v[0] : null;
            if (F("resource") is { } r && r.TrimEnd('/') != site + McpPath) return Error("invalid_target", "Unknown resource.");
            IssuedPair? pair;
            switch (F("grant_type"))
            {
                case "authorization_code":
                    pair = await connect.SwapCodeAsync(F("code"), F("client_id"), F("redirect_uri"), F("code_verifier"), ct);
                    break;
                case "refresh_token":
                    pair = await connect.RefreshAsync(F("refresh_token"), F("client_id"), ct);
                    break;
                default:
                    return Error("unsupported_grant_type", "Use authorization_code or refresh_token.");
            }
            if (pair is null) return Error("invalid_grant", "It is unknown, used, expired or was taken back. Connect again.");
            return Results.Json(new
            {
                access_token = pair.Access, token_type = "Bearer", expires_in = pair.ExpiresIn, refresh_token = pair.Refresh,
                scope = pair.CanWrite ? $"{ConnectRules.ReadScope} {ConnectRules.WriteScope}" : ConnectRules.ReadScope,
            });
        }).AllowAnonymous().RequireRateLimiting("hooks");
    }

    /// What is wrong with the request, for the person at the consent page; null when nothing is. Nobody is sent on to an
    /// address that wasn't checked.
    private static string? Check(ConnectRequest req, string site) =>
        ConnectRules.ClientName(req.ClientId) is null ? "Only Claude can be connected here."
        : !ConnectRules.RedirectAllowed(req.RedirectUri) ? "The request would send its answer to an address that isn't Claude's."
        : req.ResponseType != "code" || req.CodeChallengeMethod != "S256" || !ConnectRules.IsChallenge(req.CodeChallenge)
            ? "The request isn't complete. Start again in Claude."
        : req.State is { Length: > 2000 } ? "The request is too long."
        : req.Resource is { Length: > 0 } r && r.TrimEnd('/') != site + McpPath ? "The request is for another address."
        : null;

    private static IResult Error(string code, string text) =>
        Results.Json(new { error = code, error_description = text }, statusCode: StatusCodes.Status400BadRequest);
}

/// In front of /api/mcp: takes Claude's token off the request and puts the user's internal one on, good for two minutes and never
/// sent out. Without a good token the answer is the 401 that makes Claude open the consent page.
public sealed class ConnectGate(RequestDelegate next, IConfiguration config)
{
    public async Task InvokeAsync(HttpContext ctx, ConnectService connect)
    {
        if (!ctx.Request.Path.Equals(ConnectEndpoints.McpPath, StringComparison.OrdinalIgnoreCase))
        {
            await next(ctx);
            return;
        }
        var given = ctx.Request.Headers.Authorization.ToString();
        var raw = given.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? given[7..].Trim() : null;
        if (await connect.InternalTokenAsync(raw, ctx.RequestAborted) is { } token)
        {
            ctx.Request.Headers.Authorization = $"Bearer {token}";
            await next(ctx);
            return;
        }
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        ctx.Response.Headers.WWWAuthenticate = (raw is null ? "Bearer " : "Bearer error=\"invalid_token\", ")
            + $"resource_metadata=\"{ConnectEndpoints.PublicUrl(config)}{ConnectEndpoints.MetadataPath}\", scope=\"{ConnectRules.ReadScope} {ConnectRules.WriteScope}\"";
        await ctx.Response.WriteAsJsonAsync(new { error = "invalid_token", error_description = "Connect Claude to GrowthDesk first." });
    }
}
