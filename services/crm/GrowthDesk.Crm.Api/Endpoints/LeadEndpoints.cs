using System.Security.Claims;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Scoring;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record LeadRow(Guid Id, string Title, decimal? Value, Guid ContactId, string ContactName,
    Guid PipelineId, Guid StageId, string StageName, string StageKind, Guid? AssignedMemberId, string? AssignedName,
    string Source, DateTime CreatedAt, DateTime UpdatedAt, DateTime StageChangedAt,
    int Score, string Temperature, string? ScoreReason);
public sealed record StageChangeRow(DateTime At, string? FromStage, string ToStage, string By);
public sealed record LeadDetail(LeadRow Lead, string? Notes, IReadOnlyList<StageChangeRow> History);
public sealed record NewLead(Guid ContactId, Guid? PipelineId, Guid? StageId, string? Title, decimal? Value,
    Guid? AssignedMemberId, string? Source);
public sealed record LeadUpdate(string? Title, decimal? Value);
public sealed record MoveBody(Guid StageId);
public sealed record AssignBody(Guid? MemberId);

public static class LeadEndpoints
{
    public static void MapLeadEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/leads", List);
        w.MapGet("/leads/{id:guid}", Get);
        w.MapPost("/leads", Create);
        w.MapPut("/leads/{id:guid}", Update);
        w.MapPost("/leads/{id:guid}/move", Move);
        w.MapPost("/leads/{id:guid}/assign", Assign);
    }

    /// One projection for every lead list, so the board, contact page and lead page agree.
    internal static IQueryable<LeadRow> Rows(IQueryable<Lead> q) =>
        q.Select(l => new LeadRow(l.Id, l.Title, l.Value, l.ContactId, l.Contact!.FirstName + " " + l.Contact.LastName,
            l.PipelineId, l.StageId, l.Stage!.Name, l.Stage.Kind.ToString(), l.AssignedMemberId,
            l.AssignedMember == null ? null : l.AssignedMember.DisplayName,
            l.Source, l.CreatedAt, l.UpdatedAt, l.StageChangedAt,
            l.Score, l.Temperature.ToString(), l.ScoreReason));

    /// assigned: "me", "unassigned", or a member id. temperature: Hot, Warm or Cool.
    /// Seats only ever see their own leads (query filter).
    private static async Task<IResult> List(CrmDb db, WorkspaceAccess access, TimeProvider clock, Guid? pipelineId,
        string? assigned, string? search, string? temperature, CancellationToken ct)
    {
        var q = db.Leads.AsNoTracking();
        if (Enum.TryParse<Temperature>(temperature, true, out var band) && Enum.IsDefined(band))
            q = q.Where(l => l.Temperature == band);
        if (pipelineId is { } pid) q = q.Where(l => l.PipelineId == pid);
        if (assigned == "me") q = q.Where(l => l.AssignedMemberId == access.MemberId);
        else if (assigned == "unassigned") q = q.Where(l => l.AssignedMemberId == null);
        else if (Guid.TryParse(assigned, out var mid)) q = q.Where(l => l.AssignedMemberId == mid);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            q = q.Where(l => EF.Functions.ILike(l.Title, pattern, "\\")
                || EF.Functions.ILike(l.Contact!.FirstName + " " + l.Contact.LastName, pattern, "\\"));
        }
        // The board shows open leads plus anything closed in the last 30 days.
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-30);
        q = q.Where(l => l.Stage!.Kind == StageKind.Open || l.StageChangedAt >= since);
        // Order and limit on the entity query: EF can't order by a property of the projected record.
        return Results.Ok(await Rows(q.OrderByDescending(l => l.StageChangedAt).Take(500)).ToListAsync(ct));
    }

    private static async Task<IResult> Get(Guid id, CrmDb db, CancellationToken ct)
    {
        var lead = await Rows(db.Leads.AsNoTracking().Where(l => l.Id == id)).FirstOrDefaultAsync(ct);
        if (lead is null) return CrmResults.NotFound("Lead");
        var notes = await db.Leads.AsNoTracking().Where(l => l.Id == id).Select(l => l.Notes).SingleAsync(ct);
        return Results.Ok(new LeadDetail(lead, notes, await HistoryAsync(db, id, ct)));
    }

    private static async Task<IResult> Create(NewLead req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        ClaimsPrincipal user, TimeProvider clock, ScoringService scoring, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var title = req.Title?.Trim() ?? "";
        if (title.Length is < 1 or > 160) return CrmResults.Invalid("title", "Enter a title of up to 160 characters.");
        if (req.Value is < 0 or > 999_999_999) return CrmResults.Invalid("value", "Enter a value from 0 to 999,999,999.");
        if (!await db.Contacts.AnyAsync(c => c.Id == req.ContactId, ct)) return CrmResults.Invalid("contactId", "Choose a contact.");

        var pipeline = req.PipelineId is { } pid
            ? await db.Pipelines.Include(p => p.Stages).FirstOrDefaultAsync(p => p.Id == pid, ct)
            : await db.Pipelines.Include(p => p.Stages).OrderByDescending(p => p.IsDefault).ThenBy(p => p.Position).FirstOrDefaultAsync(ct);
        if (pipeline is null) return CrmResults.Invalid("pipelineId", "Choose a pipeline.");
        var stage = req.StageId is { } sid
            ? pipeline.Stages.FirstOrDefault(s => s.Id == sid)
            : pipeline.Stages.Where(s => s.Kind == StageKind.Open).MinBy(s => s.Position);
        if (stage is null) return CrmResults.Invalid("stageId", "Choose a stage of this pipeline.");

        // A seat's new lead is its own; a manager may assign it to any active member who can edit, or leave it open.
        var assignee = access.SeatMemberId;
        if (assignee is null && req.AssignedMemberId is { } aid)
        {
            if (!await CanTakeLeadsAsync(db, aid, ct)) return CrmResults.Invalid("assignedMemberId", "Choose an active manager or seat.");
            assignee = aid;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var lead = new Lead
        {
            ContactId = req.ContactId, PipelineId = pipeline.Id, StageId = stage.Id, Title = title, Value = req.Value,
            AssignedMemberId = assignee, Source = string.IsNullOrWhiteSpace(req.Source) ? "Manual" : req.Source.Trim()[..Math.Min(40, req.Source.Trim().Length)],
            CreatedAt = now, UpdatedAt = now, StageChangedAt = now
        };
        db.Leads.Add(lead);
        db.StageChanges.Add(new LeadStageChange { LeadId = lead.Id, ToStageId = stage.Id, At = now, By = Who(user) });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Lead", lead.Id.ToString(), $"{access.AuditTag} {pipeline.Name} / {stage.Name}");
        await scoring.RescoreLeadAsync(lead.Id, askAi: true, ct);
        var row = await Rows(db.Leads.AsNoTracking().Where(l => l.Id == lead.Id)).SingleAsync(ct);
        return Results.Created($"/api/crm/w/{access.Slug}/leads/{lead.Id}", row);
    }

    private static async Task<IResult> Update(Guid id, LeadUpdate req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, ScoringService scoring, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var title = req.Title?.Trim() ?? "";
        if (title.Length is < 1 or > 160) return CrmResults.Invalid("title", "Enter a title of up to 160 characters.");
        if (req.Value is < 0 or > 999_999_999) return CrmResults.Invalid("value", "Enter a value from 0 to 999,999,999.");
        var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return CrmResults.NotFound("Lead");

        lead.Title = title;
        lead.Value = req.Value;
        lead.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Lead", id.ToString(), access.AuditTag);
        await scoring.RescoreLeadAsync(id, askAi: true, ct);   // the value or title may move it between bands
        return await Get(id, db, ct);
    }

    [ConnectorMayWrite]   // Day 30
    private static async Task<IResult> Move(Guid id, MoveBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var lead = await db.Leads.Include(l => l.Stage).FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return CrmResults.NotFound("Lead");
        var to = await db.Stages.FirstOrDefaultAsync(s => s.Id == req.StageId && s.PipelineId == lead.PipelineId, ct);
        if (to is null) return CrmResults.Invalid("stageId", "Choose a stage of this lead's pipeline.");
        if (to.Id == lead.StageId) return await Get(id, db, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var from = lead.Stage!;
        db.StageChanges.Add(new LeadStageChange { LeadId = id, FromStageId = from.Id, ToStageId = to.Id, At = now, By = Who(user) });
        lead.StageId = to.Id;
        lead.StageChangedAt = now;
        lead.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("StageChange", "Lead", id.ToString(), $"{access.AuditTag} {from.Name} -> {to.Name}");
        return await Get(id, db, ct);
    }

    private static async Task<IResult> Assign(Guid id, AssignBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can assign leads.");
        var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return CrmResults.NotFound("Lead");
        if (req.MemberId is { } mid && !await CanTakeLeadsAsync(db, mid, ct))
            return CrmResults.Invalid("memberId", "Choose an active manager or seat.");

        lead.AssignedMemberId = req.MemberId;
        lead.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Assign", "Lead", id.ToString(), $"{access.AuditTag} to {req.MemberId?.ToString() ?? "nobody"}");
        return await Get(id, db, ct);
    }

    private static Task<bool> CanTakeLeadsAsync(CrmDb db, Guid memberId, CancellationToken ct) =>
        db.Members.AnyAsync(m => m.Id == memberId && m.Active && m.Role != MemberRole.Viewer, ct);

    private static async Task<IReadOnlyList<StageChangeRow>> HistoryAsync(CrmDb db, Guid leadId, CancellationToken ct)
    {
        var names = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var rows = await db.StageChanges.AsNoTracking().Where(c => c.LeadId == leadId).OrderByDescending(c => c.At).ToListAsync(ct);
        string Name(Guid sid) => names.GetValueOrDefault(sid, "(removed stage)");
        return rows.Select(c => new StageChangeRow(c.At, c.FromStageId is { } f ? Name(f) : null, Name(c.ToStageId), c.By)).ToList();
    }

    private static string Who(ClaimsPrincipal user) =>
        user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "system";
}
