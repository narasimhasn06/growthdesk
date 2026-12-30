using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Research;

/// Wakes the worker as soon as someone asks for a check or a summary.
public sealed class ResearchSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Poke()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* already awake */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _wake.WaitAsync(timeout, ct);
}

/// Day 35: one look at every workspace that waits for a website check or a summary, or whose Monday has come.
public sealed class ResearchPasses(IServiceScopeFactory scopes)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        List<Workspace> some;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var sites = db.SeoSites.IgnoreQueryFilters().Where(s => s.Status == ResearchStatus.Waiting).Select(s => s.WorkspaceId);
            var reports = db.RivalReports.IgnoreQueryFilters().Where(r => r.Status == ResearchStatus.Waiting).Select(r => r.WorkspaceId);
            some = await db.Workspaces.AsNoTracking().Where(w => w.RivalsWeekly || sites.Contains(w.Id) || reports.Contains(w.Id)).ToListAsync(ct);
        }
        var done = 0;
        foreach (var ws in some)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            var rivals = scope.ServiceProvider.GetRequiredService<RivalService>();
            await rivals.PlanAsync(ws, ct);
            done += await scope.ServiceProvider.GetRequiredService<SeoService>().WorkAsync(ct);
            done += await rivals.WorkAsync(ws, ct);
        }
        return done;
    }
}

/// Runs when poked, and every Research:PollSeconds (60 by default); 0 switches it off, as in the tests. A worker of its own, because a slow
/// website shouldn't hold up the content calendar.
public sealed class ResearchWorker(ResearchPasses passes, ResearchSignal signal, IConfiguration config, ILogger<ResearchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Research:PollSeconds", 60);
        if (seconds <= 0) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await passes.RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Research pass failed: {Reason}", ex.Message);
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(seconds), ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
