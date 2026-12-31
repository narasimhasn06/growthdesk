using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Finance;
using Microsoft.EntityFrameworkCore;
using GrowthDesk.Crm.Api.WarRoom;

namespace GrowthDesk.Crm.Api.Assistant;

/// Day 31: one look at every workspace. Reminders first, because they can't wait. An error in one workspace doesn't stop
/// the others. Day 32: the weekly finance report, for the workspace the books belong to.
public sealed class AssistantPasses(IServiceScopeFactory scopes, IBooks books, TimeProvider clock, ILogger<AssistantPasses> log)
{
    public async Task RunAsync(CancellationToken ct)
    {
        List<Workspace> all;
        await using (var scope = scopes.CreateAsyncScope())
            all = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking()
                .Where(w => w.RemindersEnabled || w.BriefingEnabled || w.FinanceEnabled).OrderBy(w => w.Slug).ToListAsync(ct);

        foreach (var ws in all.Where(w => w.RemindersEnabled && !w.IsPaused(PauseRules.Reminders)))
            await InAsync(ws, "Reminders", sp => sp.GetRequiredService<ReminderService>().SendDueAsync(ws, ct));
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var ws in all.Where(w => w.BriefingEnabled && !w.IsPaused(PauseRules.Briefing)
                     && BriefingRules.InWindow(TimeZoneInfo.ConvertTimeFromUtc(now, BookingRules.Zone(w)), w.BriefingHour)))
            await InAsync(ws, "Briefing", sp => sp.GetRequiredService<BriefingService>().SendDueAsync(ws, ct));
        foreach (var ws in all.Where(w => w.FinanceEnabled && !w.IsPaused(PauseRules.Finance) && books.Configured(w.Slug)
                     && FinanceRules.IsDue(TimeZoneInfo.ConvertTimeFromUtc(now, BookingRules.Zone(w)), w.FinanceDay, w.FinanceHour)))
            await InAsync(ws, "Finance report", sp => sp.GetRequiredService<FinanceService>().SendDueAsync(ws, ct));
    }

    private async Task InAsync(Workspace ws, string what, Func<IServiceProvider, Task> work)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            await work(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("{What} for {Workspace} failed: {Reason}", what, ws.Slug, ex.Message);
        }
    }
}

/// Looks every Assistant:PollSeconds (60 by default; 0 switches it off, as in the tests).
public sealed class AssistantWorker(AssistantPasses passes, IConfiguration config, ILogger<AssistantWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Assistant:PollSeconds", 60);
        if (seconds <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        try
        {
            do
            {
                try { await passes.RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Assistant pass failed: {Reason}", ex.Message);
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
