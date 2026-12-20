using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 17 start-up step, once per workspace: Northpaw gets its Shopify store's domain, from Shopify:Stores:northpaw:Domain
/// (SHOPIFY_STORE_DOMAIN) or the demo store's. The other workspaces sell nothing yet and stay unconnected.
public static class CommerceSeeder
{
    public const string DemoStore = "northpaw-treats-demo.myshopify.com";

    public static async Task UpgradeToDay17Async(IServiceProvider services, IConfiguration config)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CommerceSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var pending = await db.Workspaces.Where(w => w.CommerceSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            var domain = CommerceRules.CleanShopDomain(config[CommerceRules.DomainKey(ws.Slug)])
                ?? (ws.Slug == "northpaw" ? DemoStore : null);
            if (domain is not null && ws.ShopDomain.Length == 0 && !await db.Workspaces.AnyAsync(w => w.ShopDomain == domain && w.Id != ws.Id))
                ws.ShopDomain = domain;
            ws.CommerceSetUpAt = now;
            log.LogInformation("Day 17 set-up for {Workspace}: store {Store}", ws.Slug, ws.ShopDomain.Length > 0 ? ws.ShopDomain : "none");
        }
        await db.SaveChangesAsync();
    }
}
