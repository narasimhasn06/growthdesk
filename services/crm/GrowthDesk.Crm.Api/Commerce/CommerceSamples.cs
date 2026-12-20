using System.Globalization;
using System.Text.Json.Nodes;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 17: sample deliveries for the Commerce page, shaped like Shopify's own, so the pipeline can be shown (and the
/// live site tried) without placing orders in the store. They go through the same queue, duplicate check and worker
/// as real deliveries; only the signature check is skipped, because a signed-in manager sends them.
public static class CommerceSamples
{
    public static readonly string[] Kinds = ["catalog", "order", "duplicate", "refund-first", "older-update", "unknown"];

    private sealed record SampleVariant(long Id, string Title, string Sku, decimal Price, int Stock);
    private sealed record SampleProduct(long Id, string Title, string Type, string Tags, SampleVariant[] Variants);

    private static readonly SampleProduct[] Catalog =
    [
        new(9100000001, "Salmon Crunch Bites", "Dog treats", "dog, grain-free, bestseller",
            [new(9200000011, "200 g", "NP-SAL-200", 12.99m, 140), new(9200000012, "500 g", "NP-SAL-500", 26.99m, 60)]),
        new(9100000002, "Peanut Butter Pup Cookies", "Dog treats", "dog, baked",
            [new(9200000021, "Box of 24", "NP-PBC-24", 9.49m, 220)]),
        new(9100000003, "Chicken Jerky Strips", "Dog treats", "dog, single-protein",
            [new(9200000031, "150 g", "NP-CHJ-150", 14.50m, 35)]),
        new(9100000004, "Calming Chamomile Chews", "Supplements", "dog, calming",
            [new(9200000041, "60 chews", "NP-CAL-60", 18.00m, 8)]),
    ];

    private static readonly (string First, string Last)[] People =
    [
        ("Olivia", "Hart"), ("Marcus", "Reed"), ("Priya", "Nair"), ("Daniel", "Okafor"), ("Sofia", "Lindqvist"), ("Jamal", "Carter"),
        ("Hannah", "Brooks"), ("Leo", "Martins"),
    ];

    /// Day 18: the sample catalogue's products exist only here, not in the store (so their stock can't be set there).
    public static bool IsSampleProduct(long externalId) => Catalog.Any(p => p.Id == externalId);

    /// The deliveries for one sample kind, in the order they "arrive", each with a line saying what it shows. Orders are in
    /// the store's currency (Day 18), so the samples add up with the real orders.
    public static IReadOnlyList<(string Label, CommerceDelivery Delivery)> Build(string kind, string shop, DateTime now, Random rng,
        string currency = "USD")
    {
        CommerceDelivery D(string topic, JsonObject body, string? deliveryId = null) =>
            new(deliveryId ?? $"sample-{Guid.NewGuid():N}", null, topic, shop, null, false, body.ToJsonString(), Sample: true);

        switch (kind)
        {
            case "catalog":
                return Catalog.Select(p => ($"products/update \"{p.Title}\"", D("products/update", Product(p, now, null)))).ToList();
            case "order":
            {
                var (order, name) = Order(rng, now, currency);
                return [($"orders/create {name}", D("orders/create", order))];
            }
            case "duplicate":
            {
                var (order, name) = Order(rng, now, currency);
                var id = $"sample-{Guid.NewGuid():N}";
                return [($"orders/create {name}", D("orders/create", order, id)), ($"the same delivery again", D("orders/create", order, id))];
            }
            case "refund-first":
            {
                var (order, name) = Order(rng, now, currency);
                var orderId = order["id"]!.GetValue<long>();
                var refund = new JsonObject
                {
                    ["id"] = 8_000_000_000_000 + rng.NextInt64(1, 999_999_999), ["order_id"] = orderId, ["created_at"] = Time(now),
                    ["transactions"] = new JsonArray(new JsonObject { ["kind"] = "refund", ["status"] = "success", ["amount"] = "5.00" }),
                };
                return [($"refunds/create for {name}, before the order", D("refunds/create", refund)), ($"orders/create {name}", D("orders/create", order))];
            }
            case "older-update":
            {
                var p = Catalog[0];
                return
                [
                    ($"products/update \"{p.Title}\" at {now:HH:mm}", D("products/update", Product(p, now, null))),
                    ($"an update from {now.AddHours(-1):HH:mm} arriving late (old price)", D("products/update", Product(p, now.AddHours(-1), 10.99m))),
                ];
            }
            case "unknown":
                return [("carts/update (a topic GrowthDesk doesn't use)", D("carts/update", new JsonObject { ["id"] = rng.NextInt64(1, 999_999), ["line_items"] = new JsonArray() }))];
            default:
                return [];
        }
    }

    private static JsonObject Product(SampleProduct p, DateTime updated, decimal? firstPrice)
    {
        var variants = new JsonArray();
        for (var i = 0; i < p.Variants.Length; i++)
        {
            var v = p.Variants[i];
            variants.Add(new JsonObject
            {
                ["id"] = v.Id, ["product_id"] = p.Id, ["title"] = v.Title, ["sku"] = v.Sku,
                ["price"] = Money(i == 0 && firstPrice is { } fp ? fp : v.Price), ["inventory_quantity"] = v.Stock, ["inventory_item_id"] = v.Id + 1000,
            });
        }
        return new JsonObject
        {
            ["id"] = p.Id, ["title"] = p.Title, ["handle"] = p.Title.ToLowerInvariant().Replace(' ', '-'), ["vendor"] = "Northpaw Treats",
            ["product_type"] = p.Type, ["status"] = "active", ["tags"] = p.Tags, ["updated_at"] = Time(updated), ["variants"] = variants,
        };
    }

    private static (JsonObject Order, string Name) Order(Random rng, DateTime now, string currency)
    {
        var (first, last) = People[rng.Next(People.Length)];
        var email = $"{first}.{last}.{rng.Next(100, 999)}@example.com".ToLowerInvariant();
        var id = 5_000_000_000_000 + rng.NextInt64(1, 999_999_999);
        var name = $"#S{rng.Next(1000, 9999)}";
        var lines = new JsonArray();
        var subtotal = 0m;
        var picks = Catalog.OrderBy(_ => rng.Next()).Take(rng.Next(1, 3)).ToList();
        foreach (var p in picks)
        {
            var v = p.Variants[rng.Next(p.Variants.Length)];
            var qty = rng.Next(1, 4);
            subtotal += v.Price * qty;
            lines.Add(new JsonObject
            {
                ["id"] = id + lines.Count + 1, ["product_id"] = p.Id, ["variant_id"] = v.Id, ["sku"] = v.Sku,
                ["title"] = $"{p.Title} - {v.Title}", ["quantity"] = qty, ["current_quantity"] = qty, ["price"] = Money(v.Price),
            });
        }
        var welcome = rng.Next(2) == 0;
        var discount = welcome ? Math.Round(subtotal * 0.10m, 2) : 0m;
        var subscribed = rng.Next(2) == 0;
        var order = new JsonObject
        {
            ["id"] = id, ["name"] = name, ["email"] = email, ["currency"] = currency, ["created_at"] = Time(now), ["updated_at"] = Time(now),
            ["subtotal_price"] = Money(subtotal - discount), ["total_discounts"] = Money(discount), ["total_price"] = Money(subtotal - discount),
            ["financial_status"] = "paid", ["fulfillment_status"] = null, ["cancelled_at"] = null, ["test"] = false,
            ["discount_codes"] = welcome ? new JsonArray(new JsonObject { ["code"] = "WELCOME10", ["amount"] = Money(discount), ["type"] = "percentage" }) : new JsonArray(),
            ["line_items"] = lines, ["refunds"] = new JsonArray(),
            ["customer"] = new JsonObject
            {
                ["id"] = 7_000_000_000_000 + rng.NextInt64(1, 999_999_999), ["email"] = email, ["first_name"] = first, ["last_name"] = last,
                ["email_marketing_consent"] = new JsonObject
                {
                    ["state"] = subscribed ? "subscribed" : "not_subscribed", ["opt_in_level"] = "single_opt_in", ["consent_updated_at"] = Time(now),
                },
            },
        };
        return (order, name);
    }

    /// Day 20: one sample order for the wholesale and rep samples: a given buyer (or a random one), given lines by SKU (or
    /// random ones), placed on a given day, with an optional discount code at a given percent.
    public static (string Label, CommerceDelivery Delivery) SampleOrder(string shop, DateTime placed, string currency, Random rng,
        (string First, string Last, string Email, bool Subscribed)? buyer = null, IReadOnlyList<(string Sku, int Quantity)>? lines = null,
        string? code = null, decimal codePercent = 0m, bool wholesale = false)
    {
        var (first, last) = buyer is { } b ? (b.First, b.Last) : People[rng.Next(People.Length)];
        var email = buyer?.Email ?? $"{first}.{last}.{rng.Next(100, 999)}@example.com".ToLowerInvariant();
        var subscribed = buyer?.Subscribed ?? rng.Next(2) == 0;
        var id = 5_000_000_000_000 + rng.NextInt64(1, 999_999_999);
        var name = $"#{(wholesale ? "W" : "S")}{rng.Next(1000, 9999)}";
        var picks = lines?.Select(l =>
            {
                var p = Catalog.First(x => x.Variants.Any(v => v.Sku == l.Sku));
                return (p, v: p.Variants.First(v => v.Sku == l.Sku), q: l.Quantity);
            }).ToList()
            ?? Catalog.OrderBy(_ => rng.Next()).Take(rng.Next(1, 3)).Select(p => (p, v: p.Variants[rng.Next(p.Variants.Length)], q: rng.Next(1, 4))).ToList();
        var items = new JsonArray();
        var subtotal = 0m;
        foreach (var (p, v, q) in picks)
        {
            subtotal += v.Price * q;
            items.Add(new JsonObject
            {
                ["id"] = id + items.Count + 1, ["product_id"] = p.Id, ["variant_id"] = v.Id, ["sku"] = v.Sku,
                ["title"] = $"{p.Title} - {v.Title}", ["quantity"] = q, ["current_quantity"] = q, ["price"] = Money(v.Price),
            });
        }
        var discount = code is null ? 0m : Math.Round(subtotal * codePercent / 100m, 2);
        var order = new JsonObject
        {
            ["id"] = id, ["name"] = name, ["email"] = email, ["currency"] = currency, ["created_at"] = Time(placed), ["updated_at"] = Time(placed),
            ["subtotal_price"] = Money(subtotal - discount), ["total_discounts"] = Money(discount), ["total_price"] = Money(subtotal - discount),
            ["financial_status"] = "paid", ["fulfillment_status"] = null, ["cancelled_at"] = null, ["test"] = false,
            ["discount_codes"] = code is null ? new JsonArray()
                : new JsonArray(new JsonObject { ["code"] = code, ["amount"] = Money(discount), ["type"] = "percentage" }),
            ["line_items"] = items, ["refunds"] = new JsonArray(),
            ["customer"] = new JsonObject
            {
                ["id"] = 7_000_000_000_000 + rng.NextInt64(1, 999_999_999), ["email"] = email, ["first_name"] = first, ["last_name"] = last,
                ["email_marketing_consent"] = new JsonObject
                {
                    ["state"] = subscribed ? "subscribed" : "not_subscribed", ["opt_in_level"] = "single_opt_in", ["consent_updated_at"] = Time(placed),
                },
            },
        };
        var delivery = new CommerceDelivery($"sample-{Guid.NewGuid():N}", null, "orders/create", shop, null, false, order.ToJsonString(), Sample: true);
        return ($"orders/create {name}", delivery);
    }

    private static string Money(decimal m) => m.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Time(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
}
