using System.Globalization;
using System.Text.Json;

namespace GrowthDesk.Crm.Api.Commerce;

public sealed record ShopifyCustomer(long? Id, string? Email, string? FirstName, string? LastName, string? Phone,
    string? EmailConsent, DateTime? EmailConsentAt, string? SmsConsent, DateTime? SmsConsentAt);
public sealed record ShopifyLine(long Id, long? ProductId, long? VariantId, string? Sku, string Title, int Quantity, decimal Price,
    int? CurrentQuantity = null);
/// Day 23: Goods is the part of the refund that was goods (its refund line items), not shipping; null when the payload doesn't say.
public sealed record ShopifyRefund(long Id, long OrderId, decimal Amount, decimal? Goods = null);
public sealed record ShopifyOrder(long Id, string Name, string? Email, string? Phone, string Currency, decimal Subtotal, decimal Discounts,
    decimal Total, string FinancialStatus, string? FulfillmentStatus, DateTime? CancelledAt, DateTime PlacedAt, DateTime? UpdatedAt, bool Test,
    IReadOnlyList<string> DiscountCodes, IReadOnlyList<ShopifyLine> Lines, IReadOnlyList<ShopifyRefund> Refunds, ShopifyCustomer? Customer);
public sealed record ShopifyVariant(long Id, string Title, string? Sku, decimal Price, int? InventoryQuantity, long? InventoryItemId);
public sealed record ShopifyProduct(long Id, string Title, string? Handle, string? Vendor, string? ProductType, string Status,
    IReadOnlyList<string> Tags, DateTime? UpdatedAt, IReadOnlyList<ShopifyVariant> Variants);
/// Day 18: inventory_levels/update - the available stock of one inventory item at one location.
public sealed record ShopifyInventoryLevel(long InventoryItemId, long? LocationId, int? Available, DateTime? UpdatedAt);

/// Day 17: reads Shopify's webhook payloads (the REST resource shapes: snake_case, money as strings, ids as numbers).
/// Missing optional fields read as null or zero; a payload without its id is refused, so the delivery shows as Failed.
public static class ShopifyPayloads
{
    public static ShopifyOrder Order(JsonElement o)
    {
        var id = Id(o);
        var lines = Array(o, "line_items").Select(l => new ShopifyLine(
            Long(l, "id") ?? 0, Long(l, "product_id"), Long(l, "variant_id"), Str(l, "sku"), Str(l, "title") ?? Str(l, "name") ?? "Item",
            (int)(Long(l, "quantity") ?? 0), Money(l, "price"),
            Long(l, "current_quantity") is { } left ? (int)Math.Max(0, left) : null)).ToList();
        var refunds = Array(o, "refunds").Select(r => Refund(r, id)).ToList();
        var codes = Array(o, "discount_codes").Select(d => Str(d, "code")).OfType<string>().Where(c => c.Length > 0).ToList();
        var placed = Time(o, "created_at") ?? Time(o, "processed_at") ?? DateTime.UtcNow;
        return new ShopifyOrder(id, Str(o, "name") ?? $"#{id}", Str(o, "email") ?? Str(o, "contact_email"), Str(o, "phone"),
            (Str(o, "currency") ?? "USD").ToUpperInvariant(), Money(o, "subtotal_price"), Money(o, "total_discounts"), Money(o, "total_price"),
            Str(o, "financial_status") ?? "pending", Str(o, "fulfillment_status"), Time(o, "cancelled_at"), placed, Time(o, "updated_at"),
            Bool(o, "test"), codes, lines, refunds, o.TryGetProperty("customer", out var c) && c.ValueKind == JsonValueKind.Object ? Customer(c) : null);
    }

    /// A refund: its id, its order and the money actually returned (successful refund transactions).
    public static ShopifyRefund Refund(JsonElement r, long? orderId = null)
    {
        var amount = Array(r, "transactions")
            .Where(t => Str(t, "kind") == "refund" && Str(t, "status") is null or "success")
            .Sum(t => Money(t, "amount"));
        return new ShopifyRefund(Id(r), orderId ?? Long(r, "order_id") ?? throw new JsonException("The refund has no order_id."), amount,
            RefundGoods(r, amount));
    }

    /// Day 23: the goods in a refund. Refund line items say it (their subtotal, after discounts, before tax); without them, the
    /// money returned less any shipping refund. A payload with neither gives null, and the order counts it as goods.
    public static decimal? RefundGoods(JsonElement r, decimal amount)
    {
        var lines = Array(r, "refund_line_items").ToList();
        var adjustments = Array(r, "order_adjustments").ToList();
        decimal goods;
        if (lines.Count > 0) goods = lines.Sum(l => Money(l, "subtotal"));
        else if (adjustments.Count > 0)
            goods = amount - adjustments.Where(a => Str(a, "kind") == "shipping_refund").Sum(a => Math.Abs(Money(a, "amount")));
        else return null;
        return Math.Clamp(goods, 0m, Math.Max(amount, 0m));
    }

    public static ShopifyProduct Product(JsonElement p)
    {
        var variants = Array(p, "variants").Select(v => new ShopifyVariant(
            Long(v, "id") ?? 0, Str(v, "title") ?? "Default", Str(v, "sku") is { Length: > 0 } sku ? sku : null, Money(v, "price"),
            Long(v, "inventory_quantity") is { } q ? (int)q : null, Long(v, "inventory_item_id"))).Where(v => v.Id != 0).ToList();
        return new ShopifyProduct(Id(p), Str(p, "title") ?? "Untitled product", Str(p, "handle"), Str(p, "vendor"), Str(p, "product_type"),
            (Str(p, "status") ?? "active").ToLowerInvariant(), Tags(p), Time(p, "updated_at"), variants);
    }

    /// Day 18: { "inventory_item_id": 1, "location_id": 2, "available": 7, "updated_at": "..." }. "available" is null when
    /// the item isn't tracked.
    public static ShopifyInventoryLevel InventoryLevel(JsonElement e) => new(
        Long(e, "inventory_item_id") ?? throw new JsonException("The payload has no inventory_item_id."),
        Long(e, "location_id"), Long(e, "available") is { } a ? (int)a : null, Time(e, "updated_at"));

    public static ShopifyCustomer Customer(JsonElement c)
    {
        var (email, emailAt) = Consent(c, "email_marketing_consent");
        var (sms, smsAt) = Consent(c, "sms_marketing_consent");
        return new ShopifyCustomer(Long(c, "id"), Str(c, "email"), Str(c, "first_name"), Str(c, "last_name"), Str(c, "phone"),
            email, emailAt, sms, smsAt);
    }

    public static long Id(JsonElement e) => Long(e, "id") ?? throw new JsonException("The payload has no id.");

    // ---- readers ----

    private static (string? State, DateTime? At) Consent(JsonElement c, string name) =>
        c.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.Object
            ? (Str(s, "state")?.ToLowerInvariant(), Time(s, "consent_updated_at"))
            : (null, null);

    /// Products send tags as one comma-separated string; accept an array too.
    private static List<string> Tags(JsonElement e)
    {
        if (!e.TryGetProperty("tags", out var t)) return [];
        string[] raw = t.ValueKind switch
        {
            JsonValueKind.String => (t.GetString() ?? "").Split(','),
            JsonValueKind.Array => t.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "").ToArray(),
            _ => System.Array.Empty<string>(),
        };
        return raw.Select(x => x.Trim()).Where(x => x.Length is > 0 and <= 40).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? (IEnumerable<JsonElement>)a.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    private static long? Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    /// Money comes as "12.99"; a number is accepted too. Anything unreadable is 0.
    private static decimal Money(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0m;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s)) return s;
        return 0m;
    }

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTime? Time(JsonElement e, string name) => CommerceRules.ParseTime(Str(e, name));
}
