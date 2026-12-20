using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 17 against the real database: Shopify webhooks to Northpaw are checked, stored once per delivery and applied by
/// the worker (run here by hand with the test's own clock). Ids and emails are random per run, so reruns don't collide.
[Collection(CrmCollection.Name)]
public sealed class CommerceTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/northpaw";
    private const string Hook = "/api/hooks/shopify/northpaw";
    private const string Shop = CommerceSeeder.DemoStore;
    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task The_webhook_needs_the_store_signature_and_the_connected_store()
    {
        var body = OrderJson(NewId(), Email(), DateTime.UtcNow);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(body, "orders/create", sign: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(body, "orders/create", secret: "a-guessed-secret")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(body, "orders/create", shop: "someone-else.myshopify.com")).StatusCode);
        // Harbourline has no signing secret, so nothing gets in there
        var harbour = await factory.CreateClient().SendAsync(Request("/api/hooks/shopify/harbourline", body, "orders/create", Guid.NewGuid().ToString(),
            CrmFactory.ShopifySecret, Shop));
        Assert.Equal(HttpStatusCode.Unauthorized, harbour.StatusCode);
    }

    [Fact]
    public async Task An_order_delivered_twice_is_stored_once_and_makes_a_customer_contact()
    {
        var (orderId, email) = (NewId(), Email());
        var delivery = Guid.NewGuid().ToString();
        var body = OrderJson(orderId, email, DateTime.UtcNow, subscribed: true);
        var first = await Json(await Send(body, "orders/create", delivery));
        Assert.Equal("Queued", first.GetProperty("outcome").GetString());
        Assert.Equal("Duplicate", (await Json(await Send(body, "orders/create", delivery))).GetProperty("outcome").GetString());

        await Run(DateTime.UtcNow);
        var ev = await Event(first.GetProperty("eventId").GetString()!);
        Assert.Equal(("Done", 1), (ev.GetProperty("status").GetString(), ev.GetProperty("attempts").GetInt32()));
        Assert.Contains("new contact Nora Quill", ev.GetProperty("note").GetString());

        var order = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders"))).EnumerateArray()
            .Single(o => o.GetProperty("externalId").GetInt64() == orderId);
        Assert.Equal(("Nora Quill", 3, 38.97m), (order.GetProperty("customer").GetString(), order.GetProperty("items").GetInt32(),
            order.GetProperty("total").GetDecimal()));

        // the contact came from Shopify, with the email consent the checkout recorded
        var contactId = order.GetProperty("contactId").GetString()!;
        var contact = await Json(await AsAdmin.GetAsync($"{Ws}/contacts/{contactId}"));
        Assert.Equal(("Shopify", email), (contact.GetProperty("source").GetString(), contact.GetProperty("email").GetString()));
        Assert.Contains("customer", contact.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var consent = await db.Consents.IgnoreQueryFilters().Where(c => c.ContactId == Guid.Parse(contactId)).SingleAsync();
            Assert.Equal((ConsentChannel.Email, ConsentStatus.Granted, "Shopify"), (consent.Channel, consent.Status, consent.By));
        }

        // a later update to the same order changes it; a viewer can read but not retry or send samples
        var paid = await Json(await Send(OrderJson(orderId, email, DateTime.UtcNow.AddMinutes(1), cancelled: true), "orders/updated"));
        await Run(DateTime.UtcNow);
        Assert.Equal("Done", (await Event(paid.GetProperty("eventId").GetString()!)).GetProperty("status").GetString());
        var detail = await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders/{order.GetProperty("id").GetString()}"));
        Assert.True(detail.GetProperty("order").GetProperty("cancelled").GetBoolean());
        Assert.Equal(2, detail.GetProperty("lines").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await factory.As(Vera, "Viewer").GetAsync($"{Ws}/commerce/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await factory.As(Vera, "Viewer").PostAsJsonAsync($"{Ws}/commerce/samples", new { kind = "order" })).StatusCode);
    }

    [Fact]
    public async Task A_refund_that_arrives_before_its_order_waits_and_is_counted_once()
    {
        var (orderId, email) = (NewId(), Email());
        var refundId = NewId();
        var refund = await Json(await Send(RefundJson(refundId, orderId, "5.00"), "refunds/create"));
        var t0 = DateTime.UtcNow;
        await Run(t0);
        var waiting = await Event(refund.GetProperty("eventId").GetString()!);
        Assert.Equal("Failed", waiting.GetProperty("status").GetString());
        Assert.Contains("hasn't arrived yet", waiting.GetProperty("note").GetString());
        Assert.True(waiting.GetProperty("nextAttemptAt").GetDateTime() > t0);

        await Send(OrderJson(orderId, email, DateTime.UtcNow), "orders/create");
        await Run(DateTime.UtcNow);                  // the order arrives; the refund's retry isn't due yet
        await Run(DateTime.UtcNow.AddMinutes(10));   // the refund's retry finds the order
        Assert.Equal("Done", (await Event(refund.GetProperty("eventId").GetString()!)).GetProperty("status").GetString());

        // the same refund in a second delivery, and on the order itself, is not counted again
        await Send(RefundJson(refundId, orderId, "5.00"), "refunds/create");
        await Send(OrderJson(orderId, email, DateTime.UtcNow.AddMinutes(1), refundId: refundId), "orders/updated");
        await Run(DateTime.UtcNow.AddMinutes(30));
        var order = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders"))).EnumerateArray()
            .Single(o => o.GetProperty("externalId").GetInt64() == orderId);
        Assert.Equal(5.00m, order.GetProperty("refunded").GetDecimal());
    }

    [Fact]
    public async Task An_update_that_arrives_late_does_not_undo_a_newer_one()
    {
        var productId = NewId();
        var now = DateTime.UtcNow;
        await Send(ProductJson(productId, "19.99", now), "products/update");
        var late = await Json(await Send(ProductJson(productId, "9.99", now.AddHours(-1)), "products/update"));
        await Run(DateTime.UtcNow);
        var skipped = await Event(late.GetProperty("eventId").GetString()!);
        Assert.Equal("Skipped", skipped.GetProperty("status").GetString());
        Assert.Contains("older than the copy held", skipped.GetProperty("note").GetString());
        var product = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/products"))).EnumerateArray()
            .Single(p => p.GetProperty("externalId").GetInt64() == productId);
        Assert.Equal((19.99m, 12), (product.GetProperty("variants")[0].GetProperty("price").GetDecimal(), product.GetProperty("stock").GetInt32()));
    }

    [Fact]
    public async Task A_delivery_that_keeps_failing_goes_dead_until_a_manager_retries_it()
    {
        var refund = await Json(await Send(RefundJson(NewId(), NewId(), "1.00"), "refunds/create"));   // its order never comes
        var id = refund.GetProperty("eventId").GetString()!;
        var start = DateTime.UtcNow;
        for (var i = 0; i < CommerceRules.MaxAttempts; i++) await Run(start.AddDays(i));
        var dead = await Event(id);
        Assert.Equal(("Dead", CommerceRules.MaxAttempts), (dead.GetProperty("status").GetString(), dead.GetProperty("attempts").GetInt32()));
        await Run(start.AddDays(30));
        Assert.Equal("Dead", (await Event(id)).GetProperty("status").GetString());   // no more automatic tries

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsync($"{Ws}/commerce/events/{id}/retry", null)).StatusCode);
        var retried = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/events/{id}/retry", null));
        Assert.Equal(("Pending", 0), (retried.GetProperty("status").GetString(), retried.GetProperty("attempts").GetInt32()));
        Assert.StartsWith("Retry asked by", retried.GetProperty("note").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsync($"{Ws}/commerce/events/{id}/retry", null)).StatusCode);
    }

    [Fact]
    public async Task Topics_GrowthDesk_does_not_use_are_logged_and_skipped()
    {
        var res = await Json(await Send("""{"id": 1, "token": "abc"}""", "carts/update"));
        Assert.Equal("Ignored", res.GetProperty("outcome").GetString());
        Assert.Equal("Skipped", (await Event(res.GetProperty("eventId").GetString()!)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Samples_run_through_the_pipeline_and_stay_in_their_workspace()
    {
        var sent = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/samples", new { kind = "duplicate" }));
        Assert.Equal(new[] { "Queued", "Duplicate" }, sent.EnumerateArray().Select(s => s.GetProperty("result").GetProperty("outcome").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/samples", new { kind = "nonsense" })).StatusCode);
        await Run(DateTime.UtcNow);

        var overview = await Json(await AsAdmin.GetAsync($"{Ws}/commerce"));
        Assert.Equal((Shop, true, Hook), (overview.GetProperty("shopDomain").GetString(), overview.GetProperty("secretSet").GetBoolean(),
            overview.GetProperty("hookPath").GetString()));
        Assert.True(overview.GetProperty("orders").GetInt32() >= 1);

        // Harbourline sees none of Northpaw's orders or deliveries
        var harbour = await Json(await AsAdmin.GetAsync("/api/crm/w/harbourline/commerce/orders"));
        Assert.Equal(0, harbour.GetArrayLength());
        var theirs = await Json(await AsAdmin.GetAsync("/api/crm/w/harbourline/commerce"));
        Assert.Equal(("", false), (theirs.GetProperty("shopDomain").GetString(), theirs.GetProperty("secretSet").GetBoolean()));
        // a workspace with no store gets no samples either
        Assert.Equal(HttpStatusCode.Conflict,
            (await AsAdmin.PostAsJsonAsync("/api/crm/w/harbourline/commerce/samples", new { kind = "order" })).StatusCode);
    }

    // ---- helpers ----

    private Task<HttpResponseMessage> Send(string body, string topic, string? delivery = null, bool sign = true, string? secret = null,
        string shop = Shop) =>
        factory.CreateClient().SendAsync(Request(Hook, body, topic, delivery ?? Guid.NewGuid().ToString(),
            sign ? secret ?? CrmFactory.ShopifySecret : null, shop));

    private static HttpRequestMessage Request(string path, string body, string topic, string delivery, string? secret, string shop)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add(CommerceRules.TopicHeader, topic);
        req.Headers.Add(CommerceRules.DeliveryHeader, delivery);
        req.Headers.Add(CommerceRules.ShopHeader, shop);
        if (secret is not null) req.Headers.Add(CommerceRules.SignatureHeader, CommerceRules.Sign(Encoding.UTF8.GetBytes(body), secret));
        return req;
    }

    private async Task Run(DateTime now)
    {
        Guid northpaw;
        using (var scope = factory.Services.CreateScope())
            northpaw = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.Where(w => w.Slug == "northpaw").Select(w => w.Id).SingleAsync();
        await factory.Services.GetRequiredService<CommerceProcessor>().RunOnceAsync(now, CancellationToken.None, northpaw);
    }

    private async Task<JsonElement> Event(string id) => (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/events/{id}"))).GetProperty("event");

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static long NewId() => 6_000_000_000_000 + Random.Shared.NextInt64(1, 999_999_999_999);
    private static string Email() => $"nora.quill.{Guid.NewGuid():N}@example.com";

    private static string Time(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'");

    private static string OrderJson(long id, string email, DateTime updated, bool subscribed = false, bool cancelled = false, long? refundId = null)
    {
        var cancelledAt = cancelled ? $"\"{Time(updated)}\"" : "null";
        var refunds = refundId is { } r
            ? "{ \"id\": " + r + ", \"transactions\": [ { \"kind\": \"refund\", \"status\": \"success\", \"amount\": \"5.00\" } ] }"
            : "";
        var consent = subscribed ? "subscribed" : "not_subscribed";
        return $$"""
            {
              "id": {{id}}, "name": "#T{{id % 10000}}", "email": "{{email}}", "currency": "USD",
              "created_at": "{{Time(updated.AddMinutes(-5))}}", "updated_at": "{{Time(updated)}}",
              "subtotal_price": "38.97", "total_discounts": "0.00", "total_price": "38.97", "financial_status": "paid",
              "fulfillment_status": null, "cancelled_at": {{cancelledAt}}, "test": true, "discount_codes": [],
              "line_items": [
                { "id": {{id + 1}}, "product_id": 9100000001, "variant_id": 9200000011, "sku": "NP-SAL-200", "title": "Salmon Crunch Bites", "quantity": 2, "price": "12.99" },
                { "id": {{id + 2}}, "product_id": 9100000003, "variant_id": 9200000031, "sku": "NP-CHJ-150", "title": "Chicken Jerky Strips", "quantity": 1, "price": "12.99" }
              ],
              "refunds": [{{refunds}}],
              "customer": { "id": {{id + 3}}, "email": "{{email}}", "first_name": "Nora", "last_name": "Quill", "phone": null,
                "email_marketing_consent": { "state": "{{consent}}", "consent_updated_at": "{{Time(updated)}}" } }
            }
            """;
    }

    private static string RefundJson(long id, long orderId, string amount) =>
        $$"""{ "id": {{id}}, "order_id": {{orderId}}, "transactions": [ { "kind": "refund", "status": "success", "amount": "{{amount}}" } ] }""";

    private static string ProductJson(long id, string price, DateTime updated) => $$"""
        { "id": {{id}}, "title": "Test Treat {{id % 1000}}", "status": "active", "tags": "dog", "updated_at": "{{Time(updated)}}",
          "variants": [ { "id": {{id + 1}}, "title": "100 g", "sku": "NP-TEST-{{id % 1000}}", "price": "{{price}}", "inventory_quantity": 12 } ] }
        """;
}
