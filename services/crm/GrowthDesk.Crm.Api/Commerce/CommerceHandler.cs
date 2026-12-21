using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Commerce;

public sealed record Applied(bool Skipped, string Note);

/// Day 17: applies one stored delivery to the workspace's orders, products and contacts. Every step is an upsert keyed
/// by the store's own id, so applying the same delivery twice changes nothing; an update older than the copy held
/// (by the store's updated_at) is skipped. The caller sets the workspace and saves.
public sealed class CommerceHandler(CrmDb db, TimeProvider clock)
{
    private readonly LotAllocator lots = new(db, clock);   // Day 19: which lot each unit sold came from
    private readonly CommissionKeeper commissions = new(db, clock);   // Day 20: what the order earns a rep

    public async Task<Applied> ApplyAsync(Workspace ws, CommerceEvent ev, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(ev.Payload);
        var root = doc.RootElement;
        return ev.Topic switch
        {
            "orders/create" or "orders/updated" or "orders/paid" or "orders/cancelled" or "orders/fulfilled" or "orders/partially_fulfilled"
                => await OrderAsync(ws, ShopifyPayloads.Order(root), ct),
            "refunds/create" => await RefundAsync(ShopifyPayloads.Refund(root), ct),
            "products/create" or "products/update" => (await UpsertProductAsync(ShopifyPayloads.Product(root), false, ct)).Applied,
            "inventory_levels/update" => await InventoryAsync(ws, ShopifyPayloads.InventoryLevel(root), ct),   // Day 18
            "products/delete" => await ProductDeletedAsync(ShopifyPayloads.Id(root), ct),
            "customers/create" or "customers/update" => await CustomerAsync(ws, ShopifyPayloads.Customer(root), ct),
            _ => new Applied(true, $"GrowthDesk doesn't use {ev.Topic} events."),
        };
    }

    // ---- orders ----

    private async Task<Applied> OrderAsync(Workspace ws, ShopifyOrder p, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var order = await db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.ExternalId == p.Id, ct);
        if (order is not null && CommerceRules.IsOlder(p.UpdatedAt, order.ShopUpdatedAt))
            return new Applied(true, $"Order {order.Name}: older than the copy held (store time {order.ShopUpdatedAt:u}), so nothing changed.");

        var (contact, created) = await ContactForAsync(ws, p.Customer, p.Email, p.Phone, ct);
        var isNew = order is null;
        if (order is null)
        {
            order = new ShopOrder { ExternalId = p.Id, CreatedAt = now };
            db.Orders.Add(order);
        }

        order.Name = CommerceRules.Cut(p.Name, 40);
        order.ContactId = contact?.Id ?? order.ContactId;
        order.Email = p.Email?.Trim().ToLowerInvariant() is { Length: > 0 and <= 256 } e ? e : order.Email;
        order.Currency = p.Currency.Length == 3 ? p.Currency : ws.Currency;
        order.Subtotal = p.Subtotal;
        order.Discounts = p.Discounts;
        order.Total = p.Total;
        order.FinancialStatus = CommerceRules.Cut(p.FinancialStatus, 30);
        order.FulfillmentStatus = p.FulfillmentStatus is null ? null : CommerceRules.Cut(p.FulfillmentStatus, 30);
        order.CancelledAt = p.CancelledAt;
        order.DiscountCodes = p.DiscountCodes.Select(c => CommerceRules.Cut(c, 60)).Take(10).ToList();
        order.PlacedAt = p.PlacedAt;
        order.ShopUpdatedAt = p.UpdatedAt ?? order.ShopUpdatedAt;
        order.Test = p.Test;
        order.UpdatedAt = now;
        // lines are updated in place by the store's line id: new ones added, changed ones updated, missing ones removed
        var incoming = p.Lines.Take(250).GroupBy(l => l.Id).Select(g => g.First()).ToList();
        var ids = incoming.Select(l => l.Id).ToHashSet();
        var goneLines = order.Lines.Where(l => !ids.Contains(l.ExternalId)).ToList();
        foreach (var gone in goneLines) db.OrderLines.Remove(gone);
        var current = new List<ShopOrderLine>();
        foreach (var l in incoming)
        {
            var line = order.Lines.FirstOrDefault(x => x.ExternalId == l.Id);
            if (line is null)
            {
                line = new ShopOrderLine { ExternalId = l.Id, OrderId = order.Id, WorkspaceId = ws.Id };
                db.OrderLines.Add(line);
            }
            current.Add(line);
            line.ProductExternalId = l.ProductId;
            line.VariantExternalId = l.VariantId;
            line.Sku = l.Sku is null ? null : CommerceRules.Cut(l.Sku, 100);
            line.Title = CommerceRules.Cut(l.Title, 255);
            line.Quantity = l.Quantity;
            line.CurrentQuantity = l.CurrentQuantity;   // Day 18: what is left after refunds and edits
            line.Price = l.Price;
        }
        // refunds listed on the order count once, whether refunds/create got here first or not
        var newRefunds = p.Refunds.Where(r => !order.RefundIds.Contains(r.Id)).ToList();
        if (newRefunds.Count > 0)
        {
            order.RefundIds = [.. order.RefundIds, .. newRefunds.Select(r => r.Id)];
            foreach (var nr in newRefunds) CommerceRules.AddRefund(order, nr.Amount, nr.Goods);
        }

        // Day 19: each line holds exactly what is left on it from the lots, first expiry first; a cancellation gives all back
        var lotNote = await lots.ReconcileAsync(order, current, goneLines, ct);
        var commissionNote = await commissions.ReconcileAsync(order, ct);

        var who = contact is null ? "no email or phone, so no contact" : created ? $"new contact {Name(contact)}" : Name(contact);
        var state = p.CancelledAt is not null ? "cancelled" : p.FinancialStatus;
        return new Applied(false, $"Order {order.Name} {(isNew ? "added" : "updated")}: {order.Total:0.00} {order.Currency}, " +
            $"{incoming.Sum(l => l.CurrentQuantity ?? l.Quantity)} items, {state}; {who}{(lotNote is null ? "" : $"; {lotNote}")}" +
            $"{(commissionNote is null ? "" : $"; {commissionNote}")}.");
    }

    private async Task<Applied> RefundAsync(ShopifyRefund r, CancellationToken ct)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.ExternalId == r.OrderId, ct)
            ?? throw new CommerceNotReadyException($"Order {r.OrderId} hasn't arrived yet, so the refund waits for it.");
        if (order.RefundIds.Contains(r.Id)) return new Applied(true, $"Refund {r.Id} on {order.Name} is counted already.");
        order.RefundIds = [.. order.RefundIds, r.Id];
        CommerceRules.AddRefund(order, r.Amount, r.Goods);   // Day 23: goods and shipping counted apart
        order.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        var commissionNote = await commissions.ReconcileAsync(order, ct);   // Day 20: the rep's share follows the refund
        return new Applied(false, $"Refund of {r.Amount:0.00} {order.Currency} on {order.Name}; {order.Refunded:0.00} refunded in all" +
            $"{(commissionNote is null ? "" : $"; {commissionNote}")}.");
    }

    // ---- products ----

    /// A product and its variants from a webhook or (Day 18) from the Admin API. A webhook older than the copy held is
    /// skipped; a sync is the store as it is now, so it always applies, stock included.
    public async Task<(Applied Applied, bool Added)> UpsertProductAsync(ShopifyProduct p, bool fromSync, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var product = await db.Products.Include(x => x.Variants).FirstOrDefaultAsync(x => x.ExternalId == p.Id, ct);
        if (!fromSync && product is not null && CommerceRules.IsOlder(p.UpdatedAt, product.ShopUpdatedAt))
            return (new Applied(true, $"\"{product.Title}\": older than the copy held (store time {product.ShopUpdatedAt:u}), so nothing changed."), false);
        var isNew = product is null;
        if (product is null)
        {
            product = new Product { ExternalId = p.Id, CreatedAt = now };
            db.Products.Add(product);
        }
        product.Title = CommerceRules.Cut(p.Title, 255);
        product.Handle = p.Handle is null ? null : CommerceRules.Cut(p.Handle, 255);
        product.Vendor = p.Vendor is null ? null : CommerceRules.Cut(p.Vendor, 120);
        product.ProductType = p.ProductType is null ? null : CommerceRules.Cut(p.ProductType, 120);
        product.Status = CommerceRules.Cut(p.Status, 20);
        product.Tags = [.. p.Tags];
        product.ShopUpdatedAt = p.UpdatedAt ?? product.ShopUpdatedAt;
        product.DeletedAt = null;
        product.UpdatedAt = now;

        var incoming = p.Variants.ToDictionary(v => v.Id);
        foreach (var gone in product.Variants.Where(v => !incoming.ContainsKey(v.ExternalId)).ToList())
        {
            product.Variants.Remove(gone);
            db.ProductVariants.Remove(gone);
        }
        foreach (var v in p.Variants)
        {
            var held = product.Variants.FirstOrDefault(x => x.ExternalId == v.Id);
            if (held is null)
            {
                held = new ProductVariant { ExternalId = v.Id };
                product.Variants.Add(held);
            }
            held.Title = CommerceRules.Cut(v.Title, 255);
            held.Sku = v.Sku is null ? null : CommerceRules.Cut(v.Sku, 100);
            held.Price = v.Price;
            held.InventoryItemId = v.InventoryItemId ?? held.InventoryItemId;
            // a product webhook carries the stock as it was when the product changed: it doesn't undo a newer stock change
            // (Day 18, inventory_levels/update or a level set from GrowthDesk); a sync is the store's stock now
            if (fromSync)
            {
                held.InventoryQuantity = v.InventoryQuantity;
                held.InventoryUpdatedAt = now;
            }
            else if (!CommerceRules.IsOlder(p.UpdatedAt, held.InventoryUpdatedAt))
            {
                held.InventoryQuantity = v.InventoryQuantity;
            }
        }
        var stock = product.Variants.Sum(v => v.InventoryQuantity ?? 0);
        return (new Applied(false, $"\"{product.Title}\" {(isNew ? "added" : "updated")}: {product.Variants.Count} variants, {stock} in stock, {product.Status}."),
            isNew);
    }

    /// Day 18: inventory_levels/update - the available stock of one inventory item at one location. GrowthDesk follows the
    /// store's location it found on Sync; before a sync it takes any location (a store with one location, as the demo has).
    private async Task<Applied> InventoryAsync(Workspace ws, ShopifyInventoryLevel l, CancellationToken ct)
    {
        var variant = await db.ProductVariants.FirstOrDefaultAsync(v => v.InventoryItemId == l.InventoryItemId, ct);
        if (variant is null)
            return new Applied(true, $"No product here uses inventory item {l.InventoryItemId} yet; its stock comes with the product.");
        var title = await db.Products.Where(p => p.Id == variant.ProductId).Select(p => p.Title).FirstAsync(ct);
        var name = variant.Title is "" or "Default Title" ? $"\"{title}\"" : $"\"{title}\" ({variant.Title})";
        if (ws.ShopLocationId is { } followed && l.LocationId is { } at && at != followed)
            return new Applied(true, $"{name}: stock at another location ({at}); GrowthDesk follows {ws.ShopLocationName}.");
        if (l.Available is null)
            return new Applied(true, $"{name}: Shopify doesn't track this item's stock.");
        if (CommerceRules.IsOlder(l.UpdatedAt, variant.InventoryUpdatedAt))
            return new Applied(true, $"{name}: a stock change older than the one held (store time {variant.InventoryUpdatedAt:u}), so nothing changed.");

        var before = variant.InventoryQuantity;
        variant.InventoryQuantity = l.Available;
        variant.InventoryUpdatedAt = l.UpdatedAt ?? clock.GetUtcNow().UtcDateTime;
        var level = CommerceRules.Stock(l.Available, ws.LowStockAt) switch
        {
            StockLevel.Out => " Out of stock.",
            StockLevel.Low => $" Low on stock (at or below {ws.LowStockAt}).",
            _ => "",
        };
        return new Applied(false, $"{name}: stock {(before is null ? "unknown" : before.ToString())} to {l.Available}.{level}");
    }

    private async Task<Applied> ProductDeletedAsync(long id, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(x => x.ExternalId == id, ct);
        if (product is null) return new Applied(true, $"Product {id} was deleted in the store; GrowthDesk never had it.");
        if (product.DeletedAt is not null) return new Applied(true, $"\"{product.Title}\" is marked deleted already.");
        product.DeletedAt = product.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        return new Applied(false, $"\"{product.Title}\" was deleted in the store; kept here for the order history.");
    }

    // ---- customers ----

    private async Task<Applied> CustomerAsync(Workspace ws, ShopifyCustomer c, CancellationToken ct)
    {
        var (contact, created) = await ContactForAsync(ws, c, null, null, ct);
        return contact is null
            ? new Applied(true, $"Customer {c.Id} has no email or phone, so there is no contact to match.")
            : new Applied(false, $"{(created ? "New contact" : "Contact")} {Name(contact)} from Shopify customer {c.Id}.");
    }

    /// Finds the contact by email, then by phone, or makes one (source Shopify, tag "customer"). Fills a missing email,
    /// phone or name, and records marketing consent as Shopify reports it (subscribed grants, unsubscribed withdraws).
    private async Task<(Contact? Contact, bool Created)> ContactForAsync(Workspace ws, ShopifyCustomer? c, string? orderEmail,
        string? orderPhone, CancellationToken ct)
    {
        var email = (c?.Email ?? orderEmail)?.Trim().ToLowerInvariant();
        if (email is not { Length: > 3 and <= 256 } || !email.Contains('@')) email = null;
        var phone = PhoneNumbers.Normalize(c?.Phone ?? orderPhone, ws.DefaultCountry);
        if (email is null && phone is null) return (null, false);

        var now = clock.GetUtcNow().UtcDateTime;
        var contact = email is null ? null : await db.Contacts.FirstOrDefaultAsync(x => x.Email == email, ct);
        if (contact is null && phone is not null) contact = await db.Contacts.FirstOrDefaultAsync(x => x.Phone == phone, ct);
        var created = contact is null;
        if (contact is null)
        {
            contact = new Contact
            {
                FirstName = CommerceRules.Cut(c?.FirstName?.Trim() is { Length: > 0 } f ? f : "Customer", 80),
                LastName = CommerceRules.Cut(c?.LastName?.Trim() ?? "", 80),
                Email = email, Phone = phone, Source = "Shopify", Tags = ["customer"], CreatedAt = now, UpdatedAt = now,
            };
            db.Contacts.Add(contact);
        }
        else
        {
            if (contact.Email is null && email is not null) contact.Email = email;
            if (contact.Phone is null && phone is not null) contact.Phone = phone;
            if (contact.FirstName is "" or "Customer" && c?.FirstName?.Trim() is { Length: > 0 } first)
            {
                contact.FirstName = CommerceRules.Cut(first, 80);
                contact.LastName = CommerceRules.Cut(c!.LastName?.Trim() ?? "", 80);
            }
            if (!contact.Tags.Contains("customer")) contact.Tags = [.. contact.Tags, "customer"];
            contact.UpdatedAt = now;
        }

        if (c is not null)
        {
            await ConsentAsync(contact, ConsentChannel.Email, c.EmailConsent, c.EmailConsentAt, c.Id, "email_marketing_consent", ct);
            if (contact.Phone is not null)
                await ConsentAsync(contact, ConsentChannel.Sms, c.SmsConsent, c.SmsConsentAt, c.Id, "sms_marketing_consent", ct);
        }
        return (contact, created);
    }

    private async Task ConsentAsync(Contact contact, ConsentChannel channel, string? state, DateTime? at, long? customerId, string field,
        CancellationToken ct)
    {
        var want = state switch { "subscribed" => ConsentStatus.Granted, "unsubscribed" => ConsentStatus.Withdrawn, _ => (ConsentStatus?)null };
        if (want is null) return;   // not_subscribed, pending, redacted: nothing to record
        // the latest row is the channel's status; a row already added in this pass counts too
        var latest = db.Consents.Local.Where(x => x.ContactId == contact.Id && x.Channel == channel).OrderByDescending(x => x.At)
            .Select(x => (ConsentStatus?)x.Status).FirstOrDefault()
            ?? await db.Consents.Where(x => x.ContactId == contact.Id && x.Channel == channel)
                .OrderByDescending(x => x.At).ThenByDescending(x => x.Id).Select(x => (ConsentStatus?)x.Status).FirstOrDefaultAsync(ct);
        if (latest == want || (latest is null && want == ConsentStatus.Withdrawn)) return;
        db.Consents.Add(new ConsentRecord
        {
            ContactId = contact.Id, Channel = channel, Status = want.Value,
            Source = want == ConsentStatus.Granted ? "Shopify checkout opt-in" : "Unsubscribed in Shopify",
            Evidence = $"Shopify customer {customerId}: {field} = {state}",
            At = at ?? clock.GetUtcNow().UtcDateTime, By = "Shopify",
        });
    }

    private static string Name(Contact c) => $"{c.FirstName} {c.LastName}".Trim();
}
