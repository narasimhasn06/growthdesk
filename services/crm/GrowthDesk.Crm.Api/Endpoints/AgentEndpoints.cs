using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Subject and Body are for the email; without a subject there is none.
public sealed record AgentNoticeBody(string? Text, string? Subject = null, string? Body = null);

/// Day 29: what became of the AI's suggested replies, for the agents' scores.
public sealed record AgentOutcomes(int Days, string Currency, int CreditDays, IReadOnlyList<AiReplyOutcome> Replies);

/// Day 28: what the Python agents may tell the team: a report, a question the documents don't answer, a failure, the stop
/// switch. It goes to the places every team alert goes to (Telegram, Slack, the alert recipients), never to a customer.
/// The agents call this as the signed-in user, so a viewer can't. Day 29: what became of the suggested replies.
public static class AgentEndpoints
{
    public const int MaxText = 900;     // the Messaging service cuts at 1,000, and the name and the link are added
    public const int MaxBody = 5000;

    public const int MaxReplies = 2000;

    public static void MapAgentEndpoints(this RouteGroupBuilder w)
    {
        w.MapPost("/agents/notice", Notice);
        w.MapGet("/agents/outcomes", Outcomes);
    }

    /// The inbox AI's suggested replies of the last 7 or 30 days and what the customer did next. Through the contacts query, so
    /// a seat's scores count its own customers only. Call follow-ups aren't in it: no agent asks for those.
    private static async Task<IResult> Outcomes(CrmDb db, WorkspaceAccess access, TimeProvider clock, int? days, CancellationToken ct)
    {
        var span = days is 7 ? 7 : 30;
        var from = clock.GetUtcNow().UtcDateTime.AddDays(-span);
        var rows = await db.ReplyDrafts.AsNoTracking()
            .Where(d => d.CreatedAt >= from && d.ForMessageId != null && db.Contacts.Any(c => c.Id == d.ContactId))
            .OrderByDescending(d => d.CreatedAt).Take(MaxReplies)
            .Select(d => new
            {
                d.ConversationId, d.ContactId, d.CreatedAt, d.Status,
                SentAt = db.InboxMessages.Where(m => m.Id == d.SentMessageId && m.Status != MessageStatus.Blocked && m.Status != MessageStatus.Failed)
                    .Select(m => (DateTime?)m.At).FirstOrDefault(),
            }).ToListAsync(ct);
        var drafts = rows.Select(d => new OutcomeDraft(d.ConversationId, d.ContactId, d.CreatedAt, d.Status, d.SentAt)).ToList();

        var contacts = drafts.Where(d => d.SentAt is not null).Select(d => d.ContactId).Distinct().ToList();
        var answers = await db.InboxMessages.AsNoTracking()
            .Where(m => contacts.Contains(m.ContactId) && m.Direction == MessageDirection.In && m.At >= from)
            .Select(m => new { m.ContactId, m.At }).ToListAsync(ct);
        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => contacts.Contains(b.ContactId) && b.Status == BookingStatus.Booked && b.CreatedAt >= from)
            .Select(b => new { b.ContactId, b.CreatedAt }).ToListAsync(ct);
        var won = await db.Leads.AsNoTracking()
            .Where(l => contacts.Contains(l.ContactId) && l.Stage!.Kind == StageKind.Won && l.StageChangedAt >= from)
            .Select(l => new { l.ContactId, l.StageChangedAt, l.Value }).ToListAsync(ct);

        return Results.Ok(new AgentOutcomes(span, access.Currency, AiOutcomeRules.CreditDays, AiOutcomeRules.Credit(drafts,
            answers.Select(m => new OutcomeEvent(m.ContactId, m.At)),
            bookings.Select(b => new OutcomeEvent(b.ContactId, b.CreatedAt)),
            won.Select(l => new OutcomeEvent(l.ContactId, l.StageChangedAt, l.Value ?? 0)))));
    }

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
