using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Content;

/// Wakes the worker as soon as a week is planned or a post is to be written again.
public sealed class ContentSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Poke()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* already awake */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _wake.WaitAsync(timeout, ct);
}

/// Day 33: one look at every workspace that has posts to write, or (Day 34) videos to choose clips from.
public sealed class ContentPasses(IServiceScopeFactory scopes)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        List<Workspace> waiting;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var ids = db.ContentPosts.IgnoreQueryFilters().Where(p => p.Status == ContentStatus.Waiting).Select(p => p.WorkspaceId);
            var videos = db.ClipVideos.IgnoreQueryFilters().Where(v => v.Status == ClipVideoStatus.Waiting).Select(v => v.WorkspaceId);
            waiting = await db.Workspaces.AsNoTracking().Where(w => ids.Contains(w.Id) || videos.Contains(w.Id)).ToListAsync(ct);
        }
        var done = 0;
        foreach (var ws in waiting)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            done += await scope.ServiceProvider.GetRequiredService<ContentService>().WorkAsync(ws, ct);
            done += await scope.ServiceProvider.GetRequiredService<ClipService>().WorkAsync(ws, ct);
        }
        return done;
    }
}

/// Runs when poked, and every Content:PollSeconds (60 by default) for what a restart cut off; 0 switches it off, as in the tests.
public sealed class ContentWorker(ContentPasses passes, ContentSignal signal, IConfiguration config, ILogger<ContentWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Content:PollSeconds", 60);
        if (seconds <= 0) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await passes.RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Content pass failed: {Reason}", ex.Message);
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(seconds), ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
