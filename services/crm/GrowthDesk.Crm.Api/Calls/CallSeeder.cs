using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Calls;

/// Day 12 start-up step, once per workspace (MissedCallSetUpAt): Harbourline Estates gets missed-call text-back
/// switched on with the default text and no phone to ring yet (every call counts as missed until a manager adds one).
/// Other workspaces keep it off.
public static class CallSeeder
{
    private static readonly HashSet<string> On = ["harbourline"];

    public static async Task UpgradeToDay12Async(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CallSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var pending = await db.Workspaces.Where(w => w.MissedCallSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            if (On.Contains(ws.Slug)) ws.MissedCallEnabled = true;
            ws.MissedCallSetUpAt = now;
            log.LogInformation("Day 12 set-up for {Workspace}: missed-call text-back {State}", ws.Slug, ws.MissedCallEnabled ? "on" : "off");
        }
        if (pending.Count > 0) await db.SaveChangesAsync();
    }
}
