using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Assistant;

/// Day 31 start-up step, once per workspace (AssistantSetUpAt): Harbourline gets the briefing at 7am and reminders one hour
/// before; the others keep both off.
public static class AssistantSeeder
{
    public static async Task UpgradeToDay31Async(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AssistantSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var pending = await db.Workspaces.Where(w => w.AssistantSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            if (ws.Slug == "harbourline") ws.BriefingEnabled = ws.RemindersEnabled = true;
            ws.AssistantSetUpAt = now;
            log.LogInformation("Day 31 set-up for {Workspace}: briefing and reminders {State}", ws.Slug, ws.BriefingEnabled ? "on" : "off");
        }
        if (pending.Count > 0) await db.SaveChangesAsync();
    }

    /// Day 32, once per workspace (FinanceSetUpAt): Harbourline gets the weekly finance report. Nothing is sent until the books
    /// are connected (Zoho:* settings).
    public static async Task UpgradeToDay32Async(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        await db.Workspaces.Where(w => w.FinanceSetUpAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(w => w.FinanceEnabled, w => w.Slug == "harbourline").SetProperty(w => w.FinanceSetUpAt, now));
    }
}
