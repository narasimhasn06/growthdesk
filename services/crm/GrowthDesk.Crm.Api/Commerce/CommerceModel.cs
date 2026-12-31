using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 17: what happened to one webhook delivery. Pending: waiting for the worker. Done: applied. Skipped: nothing to
/// do (a topic GrowthDesk doesn't use, or an update older than the copy it holds). Failed: an error; the worker tries it
/// again at NextAttemptAt. Dead: failed CommerceRules.MaxAttempts times and waits for a person to press Retry.
public enum CommerceEventStatus { Pending, Done, Skipped, Failed, Dead }

/// Day 17: one webhook delivery from the store, kept as it arrived. The webhook answers Shopify as soon as the row is
/// saved; the worker applies it afterwards, so a slow step never makes Shopify retry or give up on the address.
/// DeliveryId (X-Shopify-Webhook-Id) is unique per workspace: a delivery that arrives twice is stored once.
public sealed class CommerceEvent : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Source { get; set; } = CommerceRules.Shopify;
    public string DeliveryId { get; set; } = "";
    public string? EventId { get; set; }            // X-Shopify-Event-Id: the same store action, whatever the delivery
    public string Topic { get; set; } = "";         // orders/create, products/update...
    public string Shop { get; set; } = "";          // the store's myshopify.com domain
    public string? ResourceId { get; set; }         // the order, product or customer id in the store
    public bool Test { get; set; }                  // Shopify's "Send test" button
    public bool Sample { get; set; }                // made by the Commerce page's sample buttons
    public DateTime? TriggeredAt { get; set; }      // when the store action happened (X-Shopify-Triggered-At)
    public DateTime ReceivedAt { get; set; }
    public string Payload { get; set; } = "{}";
    public CommerceEventStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public DateTime? FailedAt { get; set; }         // Day 36: the last time applying it failed
    public string? Note { get; set; }               // what applying it did, or the last error
}

/// Day 17: a product in the store, kept up to date by products/* webhooks. ShopUpdatedAt is the store's own
/// updated_at, so an older update that arrives late is skipped instead of undoing a newer one.
public sealed class Product : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public long ExternalId { get; set; }
    public string Title { get; set; } = "";
    public string? Handle { get; set; }
    public string? Vendor { get; set; }
    public string? ProductType { get; set; }
    public string Status { get; set; } = "active";  // active, draft, archived
    public List<string> Tags { get; set; } = [];
    public DateTime? ShopUpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }        // deleted in the store; kept for the order history
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<ProductVariant> Variants { get; set; } = [];
}

public sealed class ProductVariant : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ProductId { get; set; }
    public long ExternalId { get; set; }
    public string Title { get; set; } = "";
    public string? Sku { get; set; }
    public decimal Price { get; set; }
    public int? InventoryQuantity { get; set; }     // the store's total (one location: that location's available)
    public long? InventoryItemId { get; set; }
    public DateTime? InventoryUpdatedAt { get; set; }   // Day 18: the store time of the last stock change applied
}

/// Day 17: an order from the store, linked to the contact it came from (matched by email, then phone, or created).
public sealed class ShopOrder : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public long ExternalId { get; set; }
    public string Name { get; set; } = "";          // "#1001"
    public Guid? ContactId { get; set; }
    public string? Email { get; set; }
    public string Currency { get; set; } = "USD";
    public decimal Subtotal { get; set; }
    public decimal Discounts { get; set; }
    public decimal Total { get; set; }
    public decimal Refunded { get; set; }
    /// Day 23: the goods part of Refunded (shipping refunds left out); null on orders from before Day 23, read as min(Refunded, Subtotal).
    public decimal? RefundedGoods { get; set; }
    public List<long> RefundIds { get; set; } = [];   // each refund is counted once, from refunds/create or the order
    public string FinancialStatus { get; set; } = "";  // pending, paid, refunded, partially_refunded...
    public string? FulfillmentStatus { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<string> DiscountCodes { get; set; } = [];
    public DateTime PlacedAt { get; set; }
    public DateTime? ShopUpdatedAt { get; set; }
    public bool Test { get; set; }                  // a test order (Bogus Gateway), as dev stores take
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<ShopOrderLine> Lines { get; set; } = [];
}

public sealed class ShopOrderLine : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid OrderId { get; set; }
    public long ExternalId { get; set; }
    public long? ProductExternalId { get; set; }
    public long? VariantExternalId { get; set; }
    public string? Sku { get; set; }
    public string Title { get; set; } = "";
    public int Quantity { get; set; }               // as ordered
    public int? CurrentQuantity { get; set; }       // Day 18: what is left after refunds and edits; null = same as Quantity
    public decimal Price { get; set; }

    public int Left => CurrentQuantity ?? Quantity;
}
