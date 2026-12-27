using System.Security.Claims;
using GrowthDesk.Shared.Auth;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Data;

/// Runs before every /api/crm/w/{ws}/... endpoint: finds the workspace, checks the signed-in user is an
/// active member (platform admins always are, as Manager) and fills WorkspaceAccess.
/// A user who is not a member gets 404, so workspace names don't leak.
public sealed class WorkspaceFilter(CrmDb db, WorkspaceAccess access) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var slug = (http.GetRouteValue("ws") as string)?.ToLowerInvariant();
        var ws = slug is null ? null : await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Slug == slug, http.RequestAborted);
        if (ws is null) return NotFound();

        var user = http.User;
        // Day 30: a token made for Claude is good for one workspace, and only for the changes marked as open to it
        var connected = user.FindFirstValue(ConnectorClaims.Workspace);
        if (connected is not null && connected != slug) return NotFound();
        var member = await FindMemberAsync(db, ws.Id, user, http.RequestAborted);
        var isAdmin = user.IsInRole(Roles.Admin);
        if (member is null && !isAdmin) return NotFound();

        var role = isAdmin ? MemberRole.Manager : member!.Role;
        if (!isAdmin && !user.IsInRole(Roles.Agent)) role = MemberRole.Viewer;   // a global Viewer never edits
        access.Set(ws, member?.Id, role);
        if (connected is not null)
        {
            access.SetVia(user.FindFirstValue(ConnectorClaims.Client) ?? "connector");
            if (!HttpMethods.IsGet(http.Request.Method))
            {
                if (user.FindFirstValue(ConnectorClaims.Access) != ConnectorClaims.Write)
                    return CrmResults.Forbidden("This connection may only read. To let Claude make changes, disconnect it and connect it again with \"Read, and make changes\".");
                if (http.GetEndpoint()?.Metadata.GetMetadata<ConnectorMayWriteAttribute>() is null)
                    return CrmResults.Forbidden("Claude can't do this. A person does it in GrowthDesk.");
            }
        }

        if (member is { UserId: null })
        {
            member.UserId = user.FindFirstValue("sub");
            await db.SaveChangesAsync(http.RequestAborted);   // first sign-in binds the e-mail invite to the user id
        }
        return await next(ctx);
    }

    /// Matches by user id, or by e-mail for a member who hasn't signed in since being added.
    public static Task<WorkspaceMember?> FindMemberAsync(CrmDb db, Guid workspaceId, ClaimsPrincipal user, CancellationToken ct)
    {
        var sub = user.FindFirstValue("sub") ?? "";
        var email = user.FindFirstValue("email")?.ToLowerInvariant() ?? "";
        return db.Members.IgnoreQueryFilters()
            .Where(m => m.WorkspaceId == workspaceId && m.Active)
            .FirstOrDefaultAsync(m => m.UserId == sub || (m.UserId == null && m.Email == email), ct);
    }

    private static IResult NotFound() =>
        Results.Problem("Workspace not found.", statusCode: StatusCodes.Status404NotFound);
}

public static class CrmResults
{
    public static IResult Forbidden(string message) =>
        Results.Problem(message, statusCode: StatusCodes.Status403Forbidden);

    public static IResult NotFound(string what) =>
        Results.Problem($"{what} not found.", statusCode: StatusCodes.Status404NotFound);

    public static IResult Conflict(string message) =>
        Results.Problem(message, statusCode: StatusCodes.Status409Conflict);

    public static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
