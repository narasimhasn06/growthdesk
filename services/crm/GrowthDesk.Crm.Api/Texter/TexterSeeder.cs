using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Texter;

/// Day 11 start-up step, once per workspace (TexterSetUpAt): Harbourline Estates gets the AI texter switched on with
/// questions for buyers and sellers. Other workspaces keep it off; a manager can switch it on from the AI page.
public static class TexterSeeder
{
    private sealed record TexterSeed(string Timeframe, string Budget, string Area);

    private static readonly Dictionary<string, TexterSeed> Seeds = new()
    {
        ["harbourline"] = new(
            "When are you hoping to move?",
            "Roughly what budget or price range do you have in mind?",
            "Which area or postcode are you looking in?"),
    };

    public static async Task UpgradeToDay11Async(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(TexterSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var pending = await db.Workspaces.Where(w => w.TexterSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            if (Seeds.TryGetValue(ws.Slug, out var seed))
            {
                ws.TexterEnabled = true;
                if (ws.TexterTimeframeQuestion.Length == 0) ws.TexterTimeframeQuestion = seed.Timeframe;
                if (ws.TexterBudgetQuestion.Length == 0) ws.TexterBudgetQuestion = seed.Budget;
                if (ws.TexterAreaQuestion.Length == 0) ws.TexterAreaQuestion = seed.Area;
            }
            ws.TexterSetUpAt = now;
            log.LogInformation("Day 11 set-up for {Workspace}: AI texter {State}", ws.Slug, ws.TexterEnabled ? "on" : "off");
        }
        if (pending.Count > 0) await db.SaveChangesAsync();
    }
}
