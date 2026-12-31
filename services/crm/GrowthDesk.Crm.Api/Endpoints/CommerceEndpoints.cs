using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Day 18: the store's totals per currency, the store's own currency first. A store's orders come in its currency;
/// samples sent before a sync, or another store's orders, may be in another one, and are never added together.
public sealed record CurrencyTotal(string Currency, decimal Net, int Orders);
public sealed record CommerceOverview(string ShopDomain, bool SecretSet, string HookPath, string PublicBaseUrl, IReadOnlyList<string> Topics,
    int Orders, int OrdersLast30Days, IReadOnlyList<CurrencyTotal> NetLast30Days, string Currency, int Products, int Customers, int Pending,
    int Failed, int Dead, DateTime? LastEventAt,
    // Day 18: the Admin API and stock
    bool AdminApi, string ShopName, string ShopCurrency, string LocationName, int Locations, DateTime? SyncedAt, int LowStockAt, int LowStock);
public sealed record CommerceStoreBody(string? ShopDomain);
public sealed record StockBody(int? Quantity, string? RequestId);
public sealed record StockAlertBody(int? LowStockAt);
public sealed record CommerceEventRow(Guid Id, string Topic, string Status, int Attempts, DateTime ReceivedAt, DateTime? TriggeredAt,
    DateTime? ProcessedAt, DateTime? NextAttemptAt, string? Note, string? ResourceId, bool Test, bool Sample, string DeliveryId);
public sealed record CommerceEventDetail(CommerceEventRow Event, string? EventId, string Shop, string Payload);
public sealed record OrderRow(Guid Id, long ExternalId, string Name, Guid? ContactId, string? Customer, string? Email, decimal Total,
    decimal Refunded, decimal Goods, string Currency, string FinancialStatus, string? FulfillmentStatus, bool Cancelled, int Items,
    IReadOnlyList<string> DiscountCodes, DateTime PlacedAt, bool Test);
public sealed record LineLot(string Code, int Quantity, bool Recalled);   // Day 19
public sealed record OrderLineRow(string Title, string? Sku, int Quantity, int Left, decimal Price,   // Left: Day 18, after refunds
    IReadOnlyList<LineLot> Lots);   // Day 19: the lots the units came from
public sealed record OrderDetail(OrderRow Order, decimal Subtotal, decimal Discounts, IReadOnlyList<OrderLineRow> Lines);
public sealed record VariantRow(Guid Id, string Title, string? Sku, decimal Price, int? Stock, string Level);
public sealed record ProductRow(Guid Id, long ExternalId, string Title, string Status, string? Vendor, string? ProductType,
    IReadOnlyList<string> Tags, bool Deleted, int Stock, IReadOnlyList<VariantRow> Variants, DateTime? ShopUpdatedAt, bool Sample);
public sealed record SampleBody(string? Kind);
public sealed record SampleSent(string Label, ReceiveResult Result);

/// Day 17: the Shopify webhook pipeline.
/// Public: POST /api/hooks/shopify/{ws}, checked with the store's signing secret (Shopify:Stores:{ws}:WebhookSecret),
/// stored once per delivery id and answered at once; the worker applies it afterwards (Commerce/CommercePipeline.cs).
/// The team: the store's settings and counts, orders, products, the webhook log with Retry, and sample deliveries.
public static class CommerceEndpoints
{
    private const int MaxBody = 2 * 1024 * 1024;

    public static void MapShopifyHooks(this WebApplication app) =>
        app.MapPost($"{CommerceRules.HookPrefix}/{{ws}}", Receive).AllowAnonymous();

    public static void MapCommerceEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/commerce", Overview);
        w.MapPut("/commerce/store", SaveStore);
        w.MapGet("/commerce/events", Events);
        w.MapGet("/commerce/events/{id:guid}", Event);
        w.MapPost("/commerce/events/{id:guid}/retry", Retry);
        w.MapGet("/commerce/orders", Orders);
        w.MapGet("/commerce/orders/{id:guid}", Order);
        w.MapGet("/commerce/products", Products);
        w.MapPost("/commerce/samples", Samples);
        // Day 18: the Admin API
        w.MapPost("/commerce/sync", Sync);
        w.MapPut("/commerce/variants/{id:guid}/stock", SetStock);
        w.MapPut("/commerce/stock-alert", SaveStockAlert);
    }

    // ---- Shopify ----

    private static async Task<IResult> Receive(string ws, HttpRequest request, CrmDb db, WorkspaceAccess access, CommerceInbox inbox,
        IConfiguration config, ILogger<CommerceInbox> log, CancellationToken ct)
    {
        var slug = ws.ToLowerInvariant();
        var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == slug, ct);
        if (workspace is null) return Results.Problem("Workspace not found.", statusCode: StatusCodes.Status404NotFound);
        var secret = config[CommerceRules.SecretKey(slug)];
        if (string.IsNullOrEmpty(secret))
            return Results.Problem("This workspace has no Shopify signing secret set.", statusCode: StatusCodes.Status401Unauthorized);
        if (request.ContentLength is > MaxBody) return Results.Problem("Too large.", statusCode: StatusCodes.Status413PayloadTooLarge);

        var body = await ReadLimitedAsync(request.Body, MaxBody, ct);
        if (body is null) return Results.Problem("Too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
        if (!CommerceRules.SignatureValid(request.Headers[CommerceRules.SignatureHeader].FirstOrDefault(), body, secret))
        {
            log.LogWarning("Shopify webhook for {Workspace} refused: the signature didn't match", slug);
            return Results.Problem("The webhook signature didn't match.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var shop = request.Headers[CommerceRules.ShopHeader].FirstOrDefault()?.Trim().ToLowerInvariant() ?? "";
        if (workspace.ShopDomain.Length > 0 && shop != workspace.ShopDomain)
            return Results.Problem($"The store {shop} isn't connected to {workspace.Name}.", statusCode: StatusCodes.Status403Forbidden);
        var topic = request.Headers[CommerceRules.TopicHeader].FirstOrDefault()?.Trim().ToLowerInvariant();
        var delivery = request.Headers[CommerceRules.DeliveryHeader].FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(topic) || string.IsNullOrEmpty(delivery))
            return Results.Problem("The topic or webhook id header is missing.", statusCode: StatusCodes.Status400BadRequest);

        var text = Encoding.UTF8.GetString(body);
        try { using var _ = JsonDocument.Parse(text); }
        catch (JsonException) { return Results.Problem("Not JSON.", statusCode: StatusCodes.Status400BadRequest); }

        access.Set(workspace, null, MemberRole.Manager);
        var result = await inbox.ReceiveAsync(new CommerceDelivery(delivery, request.Headers[CommerceRules.EventHeader].FirstOrDefault(), topic,
            shop, CommerceRules.ParseTime(request.Headers[CommerceRules.TriggeredHeader].FirstOrDefault()),
            string.Equals(request.Headers[CommerceRules.TestHeader].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase), text), ct);
        return Results.Ok(result);
    }

    private static async Task<byte[]?> ReadLimitedAsync(Stream body, int max, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    // ---- the team ----

    private static async Task<IResult> Overview(CrmDb db, WorkspaceAccess access, IConfiguration config, TimeProvider clock, IShopifyAdmin admin,
        CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-30);
        var recent = db.Orders.AsNoTracking().Where(o => o.PlacedAt >= since && o.CancelledAt == null);
        var currency = StoreCurrency(ws);
        var net = (await recent.GroupBy(o => o.Currency)
                .Select(g => new { Currency = g.Key, Net = g.Sum(o => o.Subtotal - (o.RefundedGoods ?? (o.Refunded < o.Subtotal ? o.Refunded : o.Subtotal))), Orders = g.Count() }).ToListAsync(ct))
            .OrderByDescending(x => x.Currency == currency).ThenByDescending(x => x.Orders)
            .Select(x => new CurrencyTotal(x.Currency, x.Net, x.Orders)).ToList();
        var lowAt = ws.LowStockAt;
        var lowStock = await db.ProductVariants.AsNoTracking()
            .Where(v => v.InventoryQuantity != null && v.InventoryQuantity <= lowAt && db.Products.Any(p => p.Id == v.ProductId && p.DeletedAt == null))
            .CountAsync(ct);
        var counts = await db.CommerceEvents.AsNoTracking().Where(e => e.Source == CommerceRules.Shopify)
            .Where(e => e.Status == CommerceEventStatus.Pending || e.Status == CommerceEventStatus.Failed || e.Status == CommerceEventStatus.Dead)
            .GroupBy(e => e.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        return Results.Ok(new CommerceOverview(
            ws.ShopDomain, !string.IsNullOrEmpty(config[CommerceRules.SecretKey(ws.Slug)]), $"{CommerceRules.HookPrefix}/{ws.Slug}",
            (config["Commerce:PublicBaseUrl"] ?? "").TrimEnd('/'), CommerceRules.SubscribeTo,
            await db.Orders.CountAsync(ct), await recent.CountAsync(ct), net,
            currency, await db.Products.CountAsync(p => p.DeletedAt == null, ct),
            await db.Orders.Where(o => o.ContactId != null).Select(o => o.ContactId).Distinct().CountAsync(ct),
            counts.GetValueOrDefault(CommerceEventStatus.Pending), counts.GetValueOrDefault(CommerceEventStatus.Failed),
            counts.GetValueOrDefault(CommerceEventStatus.Dead),
            await db.CommerceEvents.Where(e => e.Source == CommerceRules.Shopify).MaxAsync(e => (DateTime?)e.ReceivedAt, ct),
            admin.Configured(ws.Slug), ws.ShopName, ws.ShopCurrency, ws.ShopLocationName, ws.ShopLocations, ws.ShopSyncedAt, ws.LowStockAt,
            lowStock));
    }

    /// Prices and the store's totals are shown in the store's own currency once a sync has read it; before that, the
    /// workspace's.
    private static string StoreCurrency(Workspace ws) => ws.ShopCurrency.Length == 3 ? ws.ShopCurrency : ws.Currency;

    private static async Task<IResult> SaveStore(CommerceStoreBody req, CrmDb db, WorkspaceAccess access, IConfiguration config,
        TimeProvider clock, IShopifyAdmin admin, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can connect a store.");
        string domain;
        if (string.IsNullOrWhiteSpace(req.ShopDomain)) domain = "";
        else if (CommerceRules.CleanShopDomain(req.ShopDomain) is { } clean) domain = clean;
        else return CrmResults.Invalid("shopDomain", "Use the store's myshopify.com address, like northpaw-treats-demo.myshopify.com.");
        if (domain.Length > 0 && await db.Workspaces.AnyAsync(w => w.ShopDomain == domain && w.Id != access.WorkspaceId, ct))
            return CrmResults.Conflict("Another workspace is connected to this store.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        if (ws.ShopDomain != domain)
        {
            // Day 18: what the last store's Admin API said belongs to that store
            ws.ShopName = ws.ShopCurrency = ws.ShopLocationName = "";
            ws.ShopLocationId = null;
            ws.ShopLocations = 0;
            ws.ShopSyncedAt = null;
        }
        ws.ShopDomain = domain;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Store", ws.Slug, $"{access.AuditTag} shop={(domain.Length > 0 ? domain : "none")}");
        return await Overview(db, access, config, clock, admin, ct);
    }

    private static async Task<IResult> Events(CrmDb db, string? status, int? take, CancellationToken ct)
    {
        var q = db.CommerceEvents.AsNoTracking().Where(e => e.Source == CommerceRules.Shopify);   // Day 22: Razorpay's are on Payments
        if (!string.IsNullOrEmpty(status))
        {
            if (!Enum.TryParse<CommerceEventStatus>(status, true, out var s) || !Enum.IsDefined(s))
                return CrmResults.Invalid("status", "Choose Pending, Done, Skipped, Failed or Dead.");
            q = q.Where(e => e.Status == s);
        }
        var rows = await q.OrderByDescending(e => e.ReceivedAt).Take(Math.Clamp(take ?? 100, 1, 300)).ToListAsync(ct);
        return Results.Ok(rows.Select(Row).ToList());
    }

    private static async Task<IResult> Event(Guid id, CrmDb db, CancellationToken ct)
    {
        var e = await db.CommerceEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return CrmResults.NotFound("Delivery");
        string pretty;
        try
        {
            using var doc = JsonDocument.Parse(e.Payload);
            pretty = JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException) { pretty = e.Payload; }
        return Results.Ok(new CommerceEventDetail(Row(e), e.EventId, e.Shop, pretty));
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// Tries a Failed or Dead delivery again on the worker's next pass (a Dead one starts a fresh round of attempts).
    private static async Task<IResult> Retry(Guid id, CrmDb db, WorkspaceAccess access, CommerceSignal signal, TimeProvider clock,
        ClaimsPrincipal user, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can retry deliveries.");
        if (!await db.CommerceEvents.AnyAsync(x => x.Id == id, ct)) return CrmResults.NotFound("Delivery");
        var who = user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "the team";
        // Day 36: one conditional update, so a double click replays it once
        var asked = await WarRoom.ReplayService.RequeueAsync(db.CommerceEvents.Where(x => x.Id == id
            && (x.Status == CommerceEventStatus.Failed || x.Status == CommerceEventStatus.Dead)), who, clock.GetUtcNow().UtcDateTime, ct);
        if (asked == 0) return CrmResults.Conflict("Only a failed or dead delivery can be retried.");
        var e = await db.CommerceEvents.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        signal.Poke();
        await audit.WriteAsync("Retry", "CommerceEvent", id.ToString(), $"{access.AuditTag} {e.Topic}");
        return Results.Ok(Row(e));
    }

    private static async Task<IResult> Orders(CrmDb db, int? take, CancellationToken ct)
    {
        var orders = await db.Orders.AsNoTracking().Include(o => o.Lines).OrderByDescending(o => o.PlacedAt)
            .Take(Math.Clamp(take ?? 100, 1, 300)).ToListAsync(ct);
        return Results.Ok(await OrderRowsAsync(db, orders, ct));
    }

    private static async Task<IResult> Order(Guid id, CrmDb db, CancellationToken ct)
    {
        var o = await db.Orders.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (o is null) return CrmResults.NotFound("Order");
        var row = (await OrderRowsAsync(db, [o], ct)).Single();
        // Day 19: the lots each line's units came from
        var taken = await (from a in db.LotAllocations.AsNoTracking()
                           join l in db.Lots.AsNoTracking() on a.LotId equals l.Id
                           where a.OrderId == id
                           select new { a.OrderLineId, l.Code, a.Quantity, l.Status }).ToListAsync(ct);
        return Results.Ok(new OrderDetail(row, o.Subtotal, o.Discounts,
            o.Lines.OrderBy(l => l.Left == 0).ThenBy(l => l.Title).Select(l => new OrderLineRow(l.Title, l.Sku, l.Quantity, l.Left, l.Price,
                taken.Where(t => t.OrderLineId == l.Id).OrderBy(t => t.Code, StringComparer.Ordinal)
                    .Select(t => new LineLot(t.Code, t.Quantity, t.Status == LotStatus.Recalled)).ToList())).ToList()));
    }

    /// Customer names come through the contact filter, so a seat sees only its own contacts' names.
    private static async Task<List<OrderRow>> OrderRowsAsync(CrmDb db, List<ShopOrder> orders, CancellationToken ct)
    {
        var ids = orders.Where(o => o.ContactId != null).Select(o => o.ContactId!.Value).Distinct().ToList();
        var names = await db.Contacts.AsNoTracking().Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim(), ct);
        return orders.Select(o => new OrderRow(o.Id, o.ExternalId, o.Name,
            o.ContactId is { } cid && names.ContainsKey(cid) ? cid : null,
            o.ContactId is { } c2 && names.TryGetValue(c2, out var n) ? n : null, o.Email, o.Total, o.Refunded, CommerceRules.Goods(o), o.Currency, o.FinancialStatus,
            o.FulfillmentStatus, o.CancelledAt is not null, o.Lines.Sum(l => l.Left), o.DiscountCodes, o.PlacedAt, o.Test)).ToList();
    }

    private static async Task<IResult> Products(CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        var lowAt = await db.Workspaces.AsNoTracking().Where(w => w.Id == access.WorkspaceId).Select(w => w.LowStockAt).SingleAsync(ct);
        var products = await db.Products.AsNoTracking().Include(p => p.Variants)
            .OrderBy(p => p.DeletedAt != null).ThenBy(p => p.Title).Take(500).ToListAsync(ct);
        return Results.Ok(products.Select(p => new ProductRow(p.Id, p.ExternalId, p.Title, p.Status, p.Vendor, p.ProductType, p.Tags,
            p.DeletedAt is not null, p.Variants.Sum(v => v.InventoryQuantity ?? 0),
            p.Variants.OrderBy(v => v.Title).Select(v => Variant(v, lowAt)).ToList(),
            p.ShopUpdatedAt, CommerceSamples.IsSampleProduct(p.ExternalId))).ToList());
    }

    private static VariantRow Variant(ProductVariant v, int lowAt) =>
        new(v.Id, v.Title, v.Sku, v.Price, v.InventoryQuantity, CommerceRules.Stock(v.InventoryQuantity, lowAt).ToString());

    // ---- Day 18: the Admin API ----

    private const string NoAdminApi =
        "The store's Admin API isn't set up: add the GrowthDesk app's client id and secret (Shopify:Stores:<workspace>:ClientId and ClientSecret).";

    /// Reads the store's name, currency, locations and whole catalogue through the Admin API.
    private static async Task<IResult> Sync(CrmDb db, WorkspaceAccess access, IShopifyAdmin admin, CommerceSync sync, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can sync the store.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        if (ws.ShopDomain.Length == 0) return CrmResults.Conflict("Connect a Shopify store first.");
        if (!admin.Configured(ws.Slug)) return CrmResults.Conflict(NoAdminApi);
        SyncResult result;
        try { result = await sync.RunAsync(ws, ct); }
        catch (ShopifyAdminException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway); }
        await audit.WriteAsync("Sync", "Store", ws.Slug,
            $"{access.AuditTag} {result.Added} added, {result.Updated} updated, {result.Variants} variants{(result.Capped ? ", capped" : "")}");
        return Results.Ok(result);
    }

    /// Sets a variant's available stock at the store's location. Shopify changes it only if the store still has the level
    /// GrowthDesk last saw, so a sale or an edit in the admin since then is never overwritten blindly.
    private static async Task<IResult> SetStock(Guid id, StockBody req, CrmDb db, WorkspaceAccess access, IShopifyAdmin admin,
        TimeProvider clock, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can set stock.");
        if (!CommerceRules.StockValid(req.Quantity))
            return CrmResults.Invalid("quantity", $"Use a whole number from 0 to {CommerceRules.MaxStock:N0}.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        if (ws.ShopDomain.Length == 0) return CrmResults.Conflict("Connect a Shopify store first.");
        if (!admin.Configured(ws.Slug)) return CrmResults.Conflict(NoAdminApi);
        var variant = await db.ProductVariants.FirstOrDefaultAsync(v => v.Id == id, ct);
        if (variant is null) return CrmResults.NotFound("Variant");
        var product = await db.Products.AsNoTracking().FirstAsync(p => p.Id == variant.ProductId, ct);
        if (CommerceSamples.IsSampleProduct(product.ExternalId))
            return CrmResults.Conflict("Sample products aren't in the store, so there is no stock to set there.");
        if (product.DeletedAt is not null) return CrmResults.Conflict("This product was deleted in the store.");
        if (variant.InventoryItemId is null || ws.ShopLocationId is null)
            return CrmResults.Conflict("GrowthDesk doesn't know this item's inventory or the store's location yet: press Sync first.");

        var quantity = req.Quantity!.Value;
        var key = Guid.TryParse(req.RequestId, out var given) ? given.ToString() : Guid.NewGuid().ToString();
        // with one location the level held is that location's, so it guards the change; with several it is a total
        var changeFrom = ws.ShopLocations <= 1 ? variant.InventoryQuantity : null;
        StockSetResult result;
        try
        {
            result = await admin.SetStockAsync(ws.Slug, ws.ShopDomain,
                new StockChange(variant.InventoryItemId.Value, ws.ShopLocationId.Value, quantity, changeFrom, key, $"growthdesk://stock/{key}"), ct);
        }
        catch (ShopifyAdminException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway); }
        if (result.Outcome == StockSetOutcome.Stale) return CrmResults.Conflict(result.Message);
        if (result.Outcome == StockSetOutcome.Refused) return CrmResults.Invalid("quantity", result.Message);

        var before = variant.InventoryQuantity;
        variant.InventoryQuantity = quantity;
        variant.InventoryUpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Stock", variant.Sku ?? variant.Id.ToString(),
            $"{access.AuditTag} \"{product.Title}\" {variant.Title}: {before?.ToString() ?? "unknown"} to {quantity} at {ws.ShopLocationName}");
        return Results.Ok(Variant(variant, ws.LowStockAt));
    }

    private static async Task<IResult> SaveStockAlert(StockAlertBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the low-stock level.");
        if (req.LowStockAt is not (>= 0 and <= 10_000)) return CrmResults.Invalid("lowStockAt", "Use a whole number from 0 to 10,000.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        ws.LowStockAt = req.LowStockAt.Value;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "StockAlert", ws.Slug, $"{access.AuditTag} low at {ws.LowStockAt}");
        return Results.Ok(new { ws.LowStockAt });
    }

    /// Sends sample deliveries through the pipeline (see CommerceSamples). For a demo, or to try the live site.
    private static async Task<IResult> Samples(SampleBody req, CrmDb db, WorkspaceAccess access, CommerceInbox inbox, TimeProvider clock,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can send sample deliveries.");
        var kind = req.Kind?.Trim().ToLowerInvariant() ?? "";
        if (!CommerceSamples.Kinds.Contains(kind))
            return CrmResults.Invalid("kind", $"Choose one of: {string.Join(", ", CommerceSamples.Kinds)}.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        if (ws.ShopDomain.Length == 0)
            return CrmResults.Conflict("Connect a Shopify store first: samples come from the connected store.");
        var shop = ws.ShopDomain;
        var sent = new List<SampleSent>();
        foreach (var (label, delivery) in CommerceSamples.Build(kind, shop, clock.GetUtcNow().UtcDateTime, Random.Shared, StoreCurrency(ws)))
            sent.Add(new SampleSent(label, await inbox.ReceiveAsync(delivery, ct)));
        await audit.WriteAsync("Sample", "CommerceEvent", kind, $"{access.AuditTag} {sent.Count} deliveries");
        return Results.Ok(sent);
    }

    private static CommerceEventRow Row(CommerceEvent e) => new(e.Id, e.Topic, e.Status.ToString(), e.Attempts, e.ReceivedAt, e.TriggeredAt,
        e.ProcessedAt, e.Status == CommerceEventStatus.Failed ? e.NextAttemptAt : null, e.Note, e.ResourceId, e.Test, e.Sample, e.DeliveryId);
}
