using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;

namespace GrowthDesk.Crm.Tests;

/// Day 17: the Shopify pipeline's rules on their own: signatures, retry timing, store domains, late updates and the
/// payload readers.
public sealed class CommerceRulesTests
{
    private const string Secret = "shpss_rules_test_secret";

    [Fact]
    public void A_signature_from_the_store_secret_is_valid_and_anything_else_is_not()
    {
        var body = Encoding.UTF8.GetBytes("""{"id":1,"name":"#1001"}""");
        var good = CommerceRules.Sign(body, Secret);
        Assert.True(CommerceRules.SignatureValid(good, body, Secret));
        Assert.False(CommerceRules.SignatureValid(good, body, "another-secret"));
        Assert.False(CommerceRules.SignatureValid(good, Encoding.UTF8.GetBytes("""{"id":1,"name":"#1002"}"""), Secret));   // body changed
        Assert.False(CommerceRules.SignatureValid(null, body, Secret));
        Assert.False(CommerceRules.SignatureValid("not base64 !!", body, Secret));
        Assert.False(CommerceRules.SignatureValid(good, body, ""));   // no secret set: nothing is valid
    }

    [Fact]
    public void Retries_wait_longer_each_time()
    {
        var waits = Enumerable.Range(1, 6).Select(CommerceRules.Backoff).ToList();
        Assert.Equal(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(4),
            TimeSpan.FromHours(4) }, waits);
        Assert.Equal(6, CommerceRules.MaxAttempts);
    }

    [Theory]
    [InlineData("northpaw-treats-demo.myshopify.com", "northpaw-treats-demo.myshopify.com")]
    [InlineData("https://Northpaw-Treats-Demo.myshopify.com/admin", "northpaw-treats-demo.myshopify.com")]
    [InlineData("northpaw.com", null)]
    [InlineData("evil.myshopify.com.example.net", null)]
    [InlineData("", null)]
    public void Store_domains_are_cleaned_or_refused(string raw, string? expected) =>
        Assert.Equal(expected, CommerceRules.CleanShopDomain(raw));

    [Fact]
    public void Only_a_known_earlier_time_counts_as_older()
    {
        var t = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(CommerceRules.IsOlder(t.AddMinutes(-1), t));
        Assert.False(CommerceRules.IsOlder(t, t));
        Assert.False(CommerceRules.IsOlder(t.AddMinutes(1), t));
        Assert.False(CommerceRules.IsOlder(null, t));
        Assert.False(CommerceRules.IsOlder(t, null));
    }

    [Fact]
    public void An_order_payload_reads_totals_lines_refunds_and_consent()
    {
        using var doc = JsonDocument.Parse("""
        {
          "id": 820982911946154508, "name": "#1001", "email": "Jon@Example.com", "currency": "usd",
          "created_at": "2026-12-20T09:15:00-05:00", "updated_at": "2026-12-20T09:20:00-05:00",
          "subtotal_price": "35.98", "total_discounts": "3.60", "total_price": "32.38", "financial_status": "partially_refunded",
          "fulfillment_status": null, "cancelled_at": null, "test": true,
          "discount_codes": [{ "code": "WELCOME10", "amount": "3.60", "type": "percentage" }],
          "line_items": [
            { "id": 1, "product_id": 9100000001, "variant_id": 9200000011, "sku": "NP-SAL-200", "title": "Salmon Crunch Bites", "quantity": 2, "price": "12.99" },
            { "id": 2, "product_id": 9100000002, "variant_id": 9200000021, "sku": "", "title": "Peanut Butter Pup Cookies", "quantity": 1, "price": "9.99" }
          ],
          "refunds": [{ "id": 509562969, "transactions": [
            { "kind": "refund", "status": "success", "amount": "5.00" },
            { "kind": "refund", "status": "failure", "amount": "99.00" } ] }],
          "customer": { "id": 115310627314723954, "email": "jon@example.com", "first_name": "Jon", "last_name": "Snow", "phone": null,
            "email_marketing_consent": { "state": "subscribed", "opt_in_level": "single_opt_in", "consent_updated_at": "2026-12-20T14:15:00Z" } }
        }
        """);
        var o = ShopifyPayloads.Order(doc.RootElement);
        Assert.Equal((820982911946154508L, "#1001", "USD"), (o.Id, o.Name, o.Currency));
        Assert.Equal((35.98m, 3.60m, 32.38m), (o.Subtotal, o.Discounts, o.Total));
        Assert.Equal(new DateTime(2026, 12, 20, 14, 15, 0, DateTimeKind.Utc), o.PlacedAt);   // -05:00 read as UTC
        Assert.True(o.Test);
        Assert.Equal(new[] { "WELCOME10" }, o.DiscountCodes);
        Assert.Equal(3, o.Lines.Sum(l => l.Quantity));
        Assert.Equal("NP-SAL-200", o.Lines[0].Sku);
        var refund = Assert.Single(o.Refunds);
        Assert.Equal((509562969L, 820982911946154508L, 5.00m), (refund.Id, refund.OrderId, refund.Amount));   // the failed one doesn't count
        Assert.Equal(("Jon", "subscribed"), (o.Customer!.FirstName, o.Customer.EmailConsent));
    }

    [Fact]
    public void A_product_payload_reads_tags_and_variants()
    {
        using var doc = JsonDocument.Parse("""
        { "id": 9100000001, "title": "Salmon Crunch Bites", "status": "ACTIVE", "tags": "dog, grain-free, , dog",
          "updated_at": "2026-12-20T10:00:00Z",
          "variants": [ { "id": 9200000011, "title": "200 g", "sku": "NP-SAL-200", "price": "12.99", "inventory_quantity": 140 },
                        { "id": 9200000012, "title": "500 g", "sku": "", "price": "26.99", "inventory_quantity": -2 } ] }
        """);
        var p = ShopifyPayloads.Product(doc.RootElement);
        Assert.Equal("active", p.Status);
        Assert.Equal(new[] { "dog", "grain-free" }, p.Tags);
        Assert.Equal(2, p.Variants.Count);
        Assert.Null(p.Variants[1].Sku);
        Assert.Equal(-2, p.Variants[1].InventoryQuantity);   // oversold stock is kept as the store says
    }

    [Fact]
    public void A_refund_payload_needs_its_order()
    {
        using var ok = JsonDocument.Parse("""{ "id": 7, "order_id": 42, "transactions": [ { "kind": "refund", "status": "success", "amount": "2.50" } ] }""");
        Assert.Equal(new ShopifyRefund(7, 42, 2.50m), ShopifyPayloads.Refund(ok.RootElement));
        using var bad = JsonDocument.Parse("""{ "id": 7, "transactions": [] }""");
        Assert.Throws<JsonException>(() => ShopifyPayloads.Refund(bad.RootElement));
    }

    [Theory]
    [InlineData("orders/create", true)]
    [InlineData("refunds/create", true)]
    [InlineData("products/delete", true)]
    [InlineData("carts/update", false)]
    [InlineData("app/uninstalled", false)]
    public void Only_the_topics_GrowthDesk_uses_are_applied(string topic, bool handled) =>
        Assert.Equal(handled, CommerceRules.Handles(topic));

    [Fact]
    public void Every_sample_kind_makes_valid_deliveries()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        foreach (var kind in CommerceSamples.Kinds)
        {
            var sent = CommerceSamples.Build(kind, "northpaw-treats-demo.myshopify.com", now, new Random(17));
            Assert.NotEmpty(sent);
            foreach (var (_, d) in sent)
            {
                using var doc = JsonDocument.Parse(d.Body);
                Assert.True(d.Sample);
                Assert.NotNull(CommerceRules.ResourceId(d.Body));
            }
        }
        var dup = CommerceSamples.Build("duplicate", "s.myshopify.com", now, new Random(1));
        Assert.Equal(dup[0].Delivery.DeliveryId, dup[1].Delivery.DeliveryId);
        var late = CommerceSamples.Build("refund-first", "s.myshopify.com", now, new Random(1));
        Assert.Equal(new[] { "refunds/create", "orders/create" }, late.Select(x => x.Delivery.Topic));
    }

    [Fact]
    public void Goods_leave_shipping_out_and_a_refund_counts_only_its_goods()
    {
        // the live SAVE-MINIMAL order: 753.06 of goods after the code, 379 shipping, 1,132.06 paid
        var o = new ShopOrder { Subtotal = 753.06m, Total = 1132.06m };
        Assert.Equal(753.06m, CommerceRules.Goods(o));

        using var ship = JsonDocument.Parse("""{ "id": 1, "order_id": 9, "refund_line_items": [], "order_adjustments": [ { "kind": "shipping_refund", "amount": "-379.00" } ], "transactions": [ { "kind": "refund", "status": "success", "amount": "379.00" } ] }""");
        var shipping = ShopifyPayloads.Refund(ship.RootElement);
        Assert.Equal((379.00m, (decimal?)0m), (shipping.Amount, shipping.Goods));
        CommerceRules.AddRefund(o, shipping.Amount, shipping.Goods);
        Assert.Equal((379.00m, 753.06m), (o.Refunded, CommerceRules.Goods(o)));

        using var line = JsonDocument.Parse("""{ "id": 2, "order_id": 9, "refund_line_items": [ { "quantity": 1, "subtotal": 253.06 } ], "transactions": [ { "kind": "refund", "status": "success", "amount": "253.06" } ] }""");
        var goods = ShopifyPayloads.Refund(line.RootElement);
        Assert.Equal(253.06m, goods.Goods);
        CommerceRules.AddRefund(o, goods.Amount, goods.Goods);
        Assert.Equal((632.06m, 500.00m), (o.Refunded, CommerceRules.Goods(o)));

        // a refund that says nothing counts as goods; never below zero
        using var bare = JsonDocument.Parse("""{ "id": 3, "order_id": 9, "transactions": [ { "kind": "refund", "status": "success", "amount": "900.00" } ] }""");
        var plain = ShopifyPayloads.Refund(bare.RootElement);
        Assert.Null(plain.Goods);
        CommerceRules.AddRefund(o, plain.Amount, plain.Goods);
        Assert.Equal(0m, CommerceRules.Goods(o));

        // an order from before Day 23 (no goods split kept) reads its refunds as goods, up to the subtotal
        Assert.Equal(150m, CommerceRules.Goods(new ShopOrder { Subtotal = 200m, Total = 279m, Refunded = 50m }));
        Assert.Equal(0m, CommerceRules.Goods(new ShopOrder { Subtotal = 200m, Total = 279m, Refunded = 279m }));
    }
}
