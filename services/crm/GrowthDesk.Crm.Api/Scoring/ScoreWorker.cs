using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Scoring;

/// Two background jobs for scoring:
/// 1. writes AI reasons for the leads in ExplainQueue, one at a time, never inside a request;
/// 2. every RefreshMinutes, rescores open leads not scored for 12 hours, so "new in the last N days"
///    rules wear off without anyone touching the lead.
public sealed class ScoreWorker(IServiceScopeFactory scopes, ExplainQueue queue, IScoreExplainer explainer, IConfiguration config,
    TimeProvider clock, ILogger<ScoreWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(ExplainLoopAsync(ct), RefreshLoopAsync(ct));

    private async Task ExplainLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in queue.ReadAllAsync(ct))
            {
                try { await ExplainAsync(job, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("AI reason for lead {Lead} not saved: {Reason}", job.LeadId, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    internal async Task ExplainAsync(ExplainJob job, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        var access = scope.ServiceProvider.GetRequiredService<WorkspaceAccess>();
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == job.WorkspaceId, ct);
        if (ws is null) return;
        access.Set(ws, null, MemberRole.Manager);

        var lead = await db.Leads.Include(l => l.Contact).FirstOrDefaultAsync(l => l.Id == job.LeadId, ct);
        if (lead is null) return;
        var rules = await db.ScoringRules.AsNoTracking().ToListAsync(ct);
        var result = LeadScorer.Score(rules, ScoringService.Facts(lead), ws.HotAt, ws.WarmAt, clock.GetUtcNow().UtcDateTime);
        if (result.Score != lead.Score || result.Temperature != lead.Temperature) return;   // changed again since; a newer job follows

        var sentence = await explainer.ExplainAsync(new ExplainInput(ws.Industry, result.Temperature, result.Score, ws.HotAt, ws.WarmAt,
            result.Hits, lead.Title, lead.Notes), ct);
        if (sentence is null) return;                                                       // keeps the rules line
        var reason = $"{result.Temperature} ({result.Score}): {sentence}";
        lead.ScoreReason = reason.Length <= LeadScorer.MaxReason ? reason : reason[..(LeadScorer.MaxReason - 1)] + "…";
        lead.ScoreReasonBy = ScoringService.ByAi;
        await db.SaveChangesAsync(ct);
    }

    private async Task RefreshLoopAsync(CancellationToken ct)
    {
        var minutes = Math.Max(5, config.GetValue("Scoring:RefreshMinutes", 60));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await RefreshOnceAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Score refresh failed: {Reason}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task RefreshOnceAsync(CancellationToken ct)
    {
        List<Workspace> workspaces;
        await using (var scope = scopes.CreateAsyncScope())
            workspaces = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().ToListAsync(ct);
        var before = clock.GetUtcNow().UtcDateTime.AddHours(-12);
        foreach (var ws in workspaces)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            var n = await scope.ServiceProvider.GetRequiredService<ScoringService>().RescoreOpenAsync(ct, before);
            if (n > 0) log.LogInformation("Score refresh {Workspace}: {Count} open leads rescored", ws.Slug, n);
        }
    }
}
