using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Bot;

/// Day 10 start-up step, once per workspace (BotSetUpAt): Falcon Sports Academy gets its WhatsApp and Telegram menu
/// bot switched on, with demo links and a price list in English and Arabic. Other workspaces keep it off; a manager
/// can switch it on from the AI page.
public static class BotSeeder
{
    private sealed record BotSeed(string RegistrationUrl, string RenewalUrl, string Pricing, string PricingAr);

    private static readonly Dictionary<string, BotSeed> Seeds = new()
    {
        ["falcon"] = new(
            "https://example.com/falcon/register",
            "https://example.com/falcon/renew",
            "Term fees (12 weeks, two sessions a week):\n• U8–U10: AED 1,100\n• U11–U14: AED 1,200\n• U15–U18: AED 1,350\n"
                + "Brothers and sisters get 10% off. The first trial session is free.",
            "رسوم الفصل (12 أسبوعاً، حصتان في الأسبوع):\n• تحت 8 إلى 10 سنوات: 1,100 درهم\n• تحت 11 إلى 14 سنة: 1,200 درهم\n"
                + "• تحت 15 إلى 18 سنة: 1,350 درهم\nخصم 10% للإخوة والأخوات، والحصة التجريبية الأولى مجانية."),
    };

    public static async Task UpgradeToDay10Async(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(BotSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        // Workspaces aren't workspace-owned (no tenant filter), so one pass covers them all.
        var pending = await db.Workspaces.Where(w => w.BotSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            if (Seeds.TryGetValue(ws.Slug, out var seed))
            {
                ws.BotEnabled = true;
                if (ws.BotRegistrationUrl.Length == 0) ws.BotRegistrationUrl = seed.RegistrationUrl;
                if (ws.BotRenewalUrl.Length == 0) ws.BotRenewalUrl = seed.RenewalUrl;
                if (ws.BotPricing.Length == 0) ws.BotPricing = seed.Pricing;
                if (ws.BotPricingAr.Length == 0) ws.BotPricingAr = seed.PricingAr;
            }
            ws.BotSetUpAt = now;
            log.LogInformation("Day 10 set-up for {Workspace}: menu bot {State}", ws.Slug, ws.BotEnabled ? "on" : "off");
        }
        if (pending.Count > 0) await db.SaveChangesAsync();
    }
}
