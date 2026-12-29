using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Voice;

/// Wakes the worker as soon as a voice note is saved.
public sealed class VoiceSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Poke()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* already awake */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _wake.WaitAsync(timeout, ct);
}

/// Day 32: one look at the voice notes of the workspace they belong to.
public sealed class VoicePasses(IServiceScopeFactory scopes, ITaskBoard board)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (board.Workspace is not { } slug) return 0;
        await using var scope = scopes.CreateAsyncScope();
        var ws = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Slug == slug, ct);
        if (ws is null) return 0;
        scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
        return await scope.ServiceProvider.GetRequiredService<VoiceTaskService>().WorkAsync(ws, ct);
    }
}

/// Runs when poked, and every Voice:PollSeconds (30 by default) for the retries; 0 switches it off, as in the tests.
public sealed class VoiceWorker(VoicePasses passes, VoiceSignal signal, IConfiguration config, ILogger<VoiceWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Voice:PollSeconds", 30);
        if (seconds <= 0) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await passes.RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Voice note pass failed: {Reason}", ex.Message);
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(seconds), ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
