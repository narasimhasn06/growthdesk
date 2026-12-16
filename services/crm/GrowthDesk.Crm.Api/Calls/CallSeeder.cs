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

    /// Day 14 start-up step, once per workspace (CallListSetUpAt): Harbourline gets the morning call list at 8am (its own
    /// time); the others keep it off. Also fills an empty voice agent ID from ElevenLabs:HarbourlineAgentId, for a
    /// deploy whose Day 13 step ran before the setting was there.
    public static async Task UpgradeToDay14Async(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var config = sp.GetRequiredService<IConfiguration>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CallSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var pending = await db.Workspaces.Where(w => w.CallListSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            if (On.Contains(ws.Slug)) ws.CallListEnabled = true;
            ws.CallListSetUpAt = now;
            log.LogInformation("Day 14 set-up for {Workspace}: call list {State}", ws.Slug, ws.CallListEnabled ? "on" : "off");
        }
        var agentId = config["ElevenLabs:HarbourlineAgentId"]?.Trim() ?? "";
        if (agentId.StartsWith("agent_", StringComparison.Ordinal) && !await db.Workspaces.AnyAsync(w => w.VoiceAgentId == agentId)
            && await db.Workspaces.FirstOrDefaultAsync(w => w.Slug == "harbourline" && w.VoiceAgentId == "") is { } harbour)
        {
            harbour.VoiceAgentId = agentId;
            harbour.VoiceEnabled = true;
            log.LogInformation("Harbourline's voice agent ID filled in from configuration");
        }
        await db.SaveChangesAsync();
    }
}
