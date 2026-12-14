using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record StageDto(Guid Id, string Name, int Position, string Kind);
public sealed record PipelineDto(Guid Id, string Name, bool IsDefault, IReadOnlyList<StageDto> Stages);
public sealed record NameBody(string? Name);
public sealed record StageBody(string? Name, string? Kind);
public sealed record StageOrder(List<Guid>? StageIds);

public static class PipelineEndpoints
{
    private const int MaxStages = 15;

    public static void MapPipelineEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/pipelines", List);
        w.MapPost("/pipelines", Create);
        w.MapPut("/pipelines/{id:guid}", Rename);
        w.MapPost("/pipelines/{id:guid}/stages", AddStage);
        w.MapPut("/pipelines/{id:guid}/stage-order", Reorder);
        w.MapPut("/stages/{id:guid}", UpdateStage);
        w.MapDelete("/stages/{id:guid}", DeleteStage);
    }

    internal static PipelineDto ToDto(Pipeline p) => new(p.Id, p.Name, p.IsDefault,
        p.Stages.OrderBy(s => s.Position).Select(s => new StageDto(s.Id, s.Name, s.Position, s.Kind.ToString())).ToList());

    private static async Task<IResult> List(CrmDb db, CancellationToken ct)
    {
        var pipelines = await db.Pipelines.AsNoTracking().Include(p => p.Stages).OrderBy(p => p.Position).ToListAsync(ct);
        return Results.Ok(pipelines.Select(ToDto));
    }

    private static async Task<IResult> Create(NameBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change pipelines.");
        if (CleanName(req.Name) is not { } name) return CrmResults.Invalid("name", "Enter a name of up to 80 characters.");
        if (await db.Pipelines.AnyAsync(p => p.Name == name, ct)) return CrmResults.Conflict("A pipeline with that name exists.");

        var position = (await db.Pipelines.MaxAsync(p => (int?)p.Position, ct) ?? -1) + 1;
        var p = new Pipeline { Name = name, Position = position, IsDefault = position == 0 };
        // Every new pipeline starts with the three stages it can't work without; rename or add more after.
        p.Stages.Add(new Stage { Name = "New", Position = 0, Kind = StageKind.Open });
        p.Stages.Add(new Stage { Name = "Won", Position = 1, Kind = StageKind.Won });
        p.Stages.Add(new Stage { Name = "Lost", Position = 2, Kind = StageKind.Lost });
        db.Pipelines.Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Pipeline", p.Id.ToString(), $"{access.AuditTag} {name}");
        return Results.Created($"/api/crm/w/{access.Slug}/pipelines/{p.Id}", ToDto(p));
    }

    private static async Task<IResult> Rename(Guid id, NameBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change pipelines.");
        if (CleanName(req.Name) is not { } name) return CrmResults.Invalid("name", "Enter a name of up to 80 characters.");
        var p = await db.Pipelines.Include(x => x.Stages).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return CrmResults.NotFound("Pipeline");
        if (await db.Pipelines.AnyAsync(x => x.Id != id && x.Name == name, ct)) return CrmResults.Conflict("A pipeline with that name exists.");

        var before = p.Name;
        p.Name = name;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Pipeline", p.Id.ToString(), $"{access.AuditTag} renamed {before} -> {name}");
        return Results.Ok(ToDto(p));
    }

    private static async Task<IResult> AddStage(Guid id, StageBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change stages.");
        if (CleanName(req.Name) is not { } name) return CrmResults.Invalid("name", "Enter a name of up to 80 characters.");
        if (!TryKind(req.Kind, out var kind)) return CrmResults.Invalid("kind", "Choose Open, Won or Lost.");
        var p = await db.Pipelines.Include(x => x.Stages).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return CrmResults.NotFound("Pipeline");
        if (p.Stages.Count >= MaxStages) return CrmResults.Conflict($"A pipeline can have up to {MaxStages} stages.");
        if (p.Stages.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return CrmResults.Conflict("This pipeline already has a stage with that name.");

        // New open stages go just before the first closed stage, so Won and Lost stay at the end.
        var ordered = p.Stages.OrderBy(s => s.Position).ToList();
        var at = kind == StageKind.Open ? ordered.FindIndex(s => s.Kind != StageKind.Open) : -1;
        var stage = new Stage { PipelineId = p.Id, Name = name, Kind = kind };
        if (at < 0) ordered.Add(stage); else ordered.Insert(at, stage);
        for (var i = 0; i < ordered.Count; i++) ordered[i].Position = i;
        db.Stages.Add(stage);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Stage", stage.Id.ToString(), $"{access.AuditTag} {p.Name}: {name} ({kind})");
        return Results.Ok(ToDto(p));
    }

    private static async Task<IResult> Reorder(Guid id, StageOrder req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change stages.");
        var p = await db.Pipelines.Include(x => x.Stages).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return CrmResults.NotFound("Pipeline");
        var ids = req.StageIds ?? [];
        if (ids.Count != p.Stages.Count || ids.Distinct().Count() != ids.Count || ids.Any(s => p.Stages.All(x => x.Id != s)))
            return CrmResults.Invalid("stageIds", "Send every stage of this pipeline exactly once.");

        for (var i = 0; i < ids.Count; i++) p.Stages.Single(s => s.Id == ids[i]).Position = i;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Pipeline", p.Id.ToString(), $"{access.AuditTag} {p.Name}: stages reordered");
        return Results.Ok(ToDto(p));
    }

    private static async Task<IResult> UpdateStage(Guid id, StageBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change stages.");
        if (CleanName(req.Name) is not { } name) return CrmResults.Invalid("name", "Enter a name of up to 80 characters.");
        if (!TryKind(req.Kind, out var kind)) return CrmResults.Invalid("kind", "Choose Open, Won or Lost.");
        var s = await db.Stages.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return CrmResults.NotFound("Stage");
        var p = await db.Pipelines.Include(x => x.Stages).SingleAsync(x => x.Id == s.PipelineId, ct);
        if (p.Stages.Any(x => x.Id != id && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return CrmResults.Conflict("This pipeline already has a stage with that name.");
        if (s.Kind == StageKind.Open && kind != StageKind.Open && p.Stages.Count(x => x.Kind == StageKind.Open) == 1)
            return CrmResults.Conflict("A pipeline needs at least one open stage.");

        var before = $"{s.Name} ({s.Kind})";
        s.Name = name;
        s.Kind = kind;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Stage", s.Id.ToString(), $"{access.AuditTag} {p.Name}: {before} -> {name} ({kind})");
        return Results.Ok(ToDto(p));
    }

    private static async Task<IResult> DeleteStage(Guid id, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change stages.");
        var s = await db.Stages.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return CrmResults.NotFound("Stage");
        // IgnoreQueryFilters + workspace check: a manager sees every lead anyway, but this must count leads
        // the caller can't see too, or the delete would fail on the foreign key instead of explaining why.
        var leads = await db.Leads.IgnoreQueryFilters().CountAsync(l => l.WorkspaceId == access.WorkspaceId && l.StageId == id, ct);
        if (leads > 0) return CrmResults.Conflict($"Move the {leads} lead(s) in this stage first.");
        var p = await db.Pipelines.Include(x => x.Stages).SingleAsync(x => x.Id == s.PipelineId, ct);
        if (s.Kind == StageKind.Open && p.Stages.Count(x => x.Kind == StageKind.Open) == 1)
            return CrmResults.Conflict("A pipeline needs at least one open stage.");

        await db.StageChanges.Where(c => c.FromStageId == id).ExecuteUpdateAsync(u => u.SetProperty(c => c.FromStageId, (Guid?)null), ct);
        p.Stages.Remove(s);
        db.Stages.Remove(s);
        var i = 0;
        foreach (var x in p.Stages.OrderBy(x => x.Position)) x.Position = i++;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Delete", "Stage", id.ToString(), $"{access.AuditTag} {p.Name}: {s.Name}");
        return Results.Ok(ToDto(p));
    }

    private static string? CleanName(string? name)
    {
        var n = name?.Trim();
        return string.IsNullOrEmpty(n) || n.Length > 80 ? null : n;
    }

    private static bool TryKind(string? kind, out StageKind value) =>
        Enum.TryParse(kind ?? "Open", true, out value) && Enum.IsDefined(value);
}
