using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Scoring;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ScoringRuleDto(Guid? Id, string Kind, string Value, int Points, string Label, bool Active);
public sealed record ScoringSettings(int HotAt, int WarmAt, IReadOnlyList<ScoringRuleDto> Rules, string AiProvider,
    IReadOnlyList<string> Kinds);
public sealed record ScoringUpdate(int HotAt, int WarmAt, List<ScoringRuleDto>? Rules);
public sealed record ScoringSaved(ScoringSettings Settings, int Rescored);
public sealed record RuleHitDto(string Label, int Points);
public sealed record LeadScoreView(int Score, string Temperature, string? Reason, string? ReasonBy, DateTime? ScoredAt,
    int LiveScore, string LiveTemperature, IReadOnlyList<RuleHitDto> Hits, int HotAt, int WarmAt);

/// Day 5 scoring. Every member can read the rules (so seats know why a lead is hot); managers change them.
public static class ScoringEndpoints
{
    public static void MapScoringEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/scoring", Get);
        w.MapPut("/scoring", Save);
        w.MapPost("/scoring/rescore", RescoreAll);
        w.MapGet("/leads/{id:guid}/score", LeadScore);
        w.MapPost("/leads/{id:guid}/rescore", RescoreLead);
    }

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, IScoreExplainer explainer, CancellationToken ct) =>
        Results.Ok(await SettingsAsync(db, access, explainer, ct));

    private static async Task<ScoringSettings> SettingsAsync(CrmDb db, WorkspaceAccess access, IScoreExplainer explainer, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var rules = await db.ScoringRules.AsNoTracking().OrderBy(r => r.Position)
            .Select(r => new ScoringRuleDto(r.Id, r.Kind.ToString(), r.Value, r.Points, r.Label, r.Active))
            .ToListAsync(ct);
        return new ScoringSettings(ws.HotAt, ws.WarmAt, rules, explainer.Provider, Enum.GetNames<ScoreRuleKind>());
    }

    /// Replaces the thresholds and the whole rule list, then rescores every open lead.
    private static async Task<IResult> Save(ScoringUpdate req, CrmDb db, WorkspaceAccess access, ScoringService scoring,
        IScoreExplainer explainer, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change scoring.");
        var problems = new Dictionary<string, string[]>();
        if (req.WarmAt is < 1 or > 99 || req.HotAt is < 2 or > 100 || req.WarmAt >= req.HotAt)
            problems["hotAt"] = ["Warm must start below Hot, both between 1 and 100."];
        var rules = req.Rules ?? [];
        if (rules.Count > LeadScorer.MaxRules) problems["rules"] = [$"Up to {LeadScorer.MaxRules} rules."];
        var parsed = new List<ScoringRule>();
        for (var i = 0; i < rules.Count && problems.Count == 0; i++)
        {
            var r = rules[i];
            if (!Enum.TryParse<ScoreRuleKind>(r.Kind, true, out var kind) || !Enum.IsDefined(kind))
            {
                problems[$"rules[{i}]"] = [$"Rule {i + 1}: choose one of {string.Join(", ", Enum.GetNames<ScoreRuleKind>())}."];
                break;
            }
            if (LeadScorer.Validate(kind, r.Value, r.Points, r.Label) is { } problem)
            {
                problems[$"rules[{i}]"] = [$"Rule {i + 1} ({r.Label?.Trim()}): {problem}"];
                break;
            }
            parsed.Add(new ScoringRule
            {
                Kind = kind, Value = LeadScorer.Normalize(kind, r.Value), Points = r.Points, Label = r.Label!.Trim(),
                Active = r.Active, Position = i
            });
        }
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        ws.HotAt = req.HotAt;
        ws.WarmAt = req.WarmAt;
        db.ScoringRules.RemoveRange(await db.ScoringRules.ToListAsync(ct));
        db.ScoringRules.AddRange(parsed);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var rescored = await scoring.RescoreOpenAsync(ct);
        await audit.WriteAsync("Update", "Scoring", ws.Id.ToString(),
            $"{access.AuditTag} {parsed.Count} rules, warm {req.WarmAt}, hot {req.HotAt}; {rescored} open leads rescored");
        return Results.Ok(new ScoringSaved(await SettingsAsync(db, access, explainer, ct), rescored));
    }

    private static async Task<IResult> RescoreAll(WorkspaceAccess access, ScoringService scoring, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can rescore every lead.");
        var n = await scoring.RescoreOpenAsync(ct);
        await audit.WriteAsync("Rescore", "Scoring", access.WorkspaceId.ToString(), $"{access.AuditTag} {n} open leads");
        return Results.Ok(new { rescored = n });
    }

    private static async Task<IResult> LeadScore(Guid id, CrmDb db, ScoringService scoring, CancellationToken ct)
    {
        var lead = await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return CrmResults.NotFound("Lead");
        var live = await scoring.BreakdownAsync(id, ct);
        var (result, ws) = live!.Value;
        return Results.Ok(new LeadScoreView(lead.Score, lead.Temperature.ToString(), lead.ScoreReason, lead.ScoreReasonBy, lead.ScoredAt,
            result.Score, result.Temperature.ToString(), result.Hits.Select(h => new RuleHitDto(h.Label, h.Points)).ToList(),
            ws.HotAt, ws.WarmAt));
    }

    /// Rescores now and, when AI is on, asks for a fresh AI reason even if the band did not change.
    private static async Task<IResult> RescoreLead(Guid id, CrmDb db, WorkspaceAccess access, ScoringService scoring, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        if (!await db.Leads.AnyAsync(l => l.Id == id, ct)) return CrmResults.NotFound("Lead");
        await scoring.RescoreLeadAsync(id, askAi: true, ct, force: true);
        db.ChangeTracker.Clear();
        return await LeadScore(id, db, scoring, ct);
    }
}
