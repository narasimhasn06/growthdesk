using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Commerce;

public sealed record SyncResult(string ShopName, string Currency, string? Location, int Locations, int Added, int Updated, int Variants,
    int Pages, bool Capped);

/// Day 18: reads the store through the Admin API: its name, currency and locations, then the whole catalogue (variants,
/// SKUs, prices and stock as they are now). Webhooks keep it current afterwards; Sync is for the first connection, after
/// a gap, or when the stock looks wrong. Products are upserted the same way the webhooks do it, so running it twice
/// changes nothing. The caller has set the workspace; this saves.
public sealed class CommerceSync(CrmDb db, IShopifyAdmin admin, CommerceHandler handler, TimeProvider clock)
{
    /// At most this many pages of 50 products (500), so one press can't run for minutes.
    public const int MaxPages = 10;

    public async Task<SyncResult> RunAsync(Workspace ws, CancellationToken ct)
    {
        var info = await admin.ShopAsync(ws.Slug, ws.ShopDomain, ct);
        if (info.Domain is { Length: > 0 } domain && !string.Equals(domain, ws.ShopDomain, StringComparison.OrdinalIgnoreCase))
            throw new ShopifyAdminException($"The credentials belong to {domain}, not {ws.ShopDomain}.");

        var active = info.Locations.Where(l => l.Active).ToList();
        ws.ShopName = CommerceRules.Cut(info.Name, 120);
        if (info.Currency.Length == 3) ws.ShopCurrency = info.Currency;
        // the primary location (where Shopify keeps stock by default), else the first active one
        var followed = active.FirstOrDefault(l => l.Id == info.PrimaryLocationId) ?? active.FirstOrDefault();
        ws.ShopLocationId = followed?.Id;
        ws.ShopLocationName = CommerceRules.Cut(followed?.Name ?? "", 120);
        ws.ShopLocations = active.Count;

        int added = 0, updated = 0, variants = 0, pages = 0;
        string? after = null;
        do
        {
            var page = await admin.ProductsAsync(ws.Slug, ws.ShopDomain, after, ct);
            foreach (var p in page.Products)
            {
                var (_, isNew) = await handler.UpsertProductAsync(p, fromSync: true, ct);
                if (isNew) added++; else updated++;
                variants += p.Variants.Count;
            }
            after = page.NextCursor;
            pages++;
        } while (after is not null && pages < MaxPages);

        ws.ShopSyncedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return new SyncResult(ws.ShopName, ws.ShopCurrency, ws.ShopLocationName.Length > 0 ? ws.ShopLocationName : null, ws.ShopLocations,
            added, updated, variants, pages, after is not null);
    }
}
