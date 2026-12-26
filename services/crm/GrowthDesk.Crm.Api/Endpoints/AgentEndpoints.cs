using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Subject and Body are for the email; without a subject there is none.
public sealed record AgentNoticeBody(string? Text, string? Subject = null, string? Body = null);

/// Day 28: what the Python agents may tell the team: a report, a question the documents don't answer, a failure, the stop
/// switch. It goes to the places every team alert goes to (Telegram, Slack, the alert recipients), never to a customer.
/// The agents call this as the signed-in user, so a viewer can't.
public static class AgentEndpoints
{
    public const int MaxText = 900;     // the Messaging service cuts at 1,000, and the name and the link are added
    public const int MaxBody = 5000;

    public static void MapAgentEndpoints(this RouteGroupBuilder w) => w.MapPost("/agents/notice", Notice);

    private static async Task<IResult> Notice(AgentNoticeBody req, CrmDb db, WorkspaceAccess access, ITeamAlerts alerts, IConfiguration config,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var text = req.Text?.Trim() ?? "";
        if (text.Length == 0) return CrmResults.Invalid("text", "Write the message.");
        if (text.Length > MaxText) text = text[..(MaxText - 1)] + "…";
        var subject = req.Subject?.Trim() ?? "";
        if (subject.Length > 120) return CrmResults.Invalid("subject", "Use up to 120 characters.");
        var body = req.Body?.Trim() ?? "";
        if (body.Length > MaxBody) return CrmResults.Invalid("body", $"Use up to {MaxBody:N0} characters.");

        var name = await db.Workspaces.AsNoTracking().Where(w => w.Id == access.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
        var link = $"{(config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/')}/agents";
        var withEmail = subject.Length > 0 && body.Length > 0;
        var result = await alerts.SendAsync($"🤖 {name}: {text}\n{link}", withEmail ? $"{name}: {subject}" : null,
            withEmail ? $"{body}\n\nWritten by the AI agents. Details: {link}" : null, ct);
        await audit.WriteAsync("AgentNotice", "Workspace", access.Slug, $"{access.AuditTag} {result.Summary}");
        return Results.Ok(result);
    }
}
