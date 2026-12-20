using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 18 against the real database, with the Admin API replaced by FakeShopifyAdmin: Sync, setting stock (guarded by
/// the level last seen), stock webhooks, refunded lines and totals per currency. Ids are random per run.
[Collection(CrmCollection.Name)]
public sealed class CommerceAdminTests : IDisposable
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/northpaw";
    private const string Hook = "/api/hooks/shopify/northpaw";
    private readonly CrmFactory factory;

    public CommerceAdminTests(CrmFactory factory)
    {
        this.factory = factory;
        factory.Shopify.Reset();
    }

    public void Dispose() => factory.Shopify.Reset();

    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private FakeShopifyAdmin Shopify => factory.Shopify;

    [Fact]
    public async Task Sync_reads_the_store_and_its_catalogue_and_running_it_again_changes_nothing()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => NewId()).ToList();
        Shopify.Catalog.Add(Product(ids[0], "Duck Neck Chews", 12, 199.00m));
        Shopify.Catalog.Add(Product(ids[1], "Lamb Lung Puffs", 40, 249.00m, secondStock: 3));
        Shopify.Catalog.Add(Product(ids[2], "Gift card", null, 500.00m));

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsync($"{Ws}/commerce/sync", null)).StatusCode);
        var first = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/sync", null));
        Assert.Equal((3, 0, 4, 2), (first.GetProperty("added").GetInt32(), first.GetProperty("updated").GetInt32(),
            first.GetProperty("variants").GetInt32(), first.GetProperty("pages").GetInt32()));
        Assert.Equal(("INR", "Shop location", 1), (first.GetProperty("currency").GetString(), first.GetProperty("location").GetString(),
            first.GetProperty("locations").GetInt32()));

        var overview = await Json(await AsAdmin.GetAsync($"{Ws}/commerce"));
        Assert.True(overview.GetProperty("adminApi").GetBoolean());
        Assert.Equal(("Northpaw Treats (test store)", "INR", "INR", "Shop location"), (overview.GetProperty("shopName").GetString(),
            overview.GetProperty("shopCurrency").GetString(), overview.GetProperty("currency").GetString(), overview.GetProperty("locationName").GetString()));
        Assert.NotEqual(JsonValueKind.Null, overview.GetProperty("syncedAt").ValueKind);

        var products = await Products();
        var lamb = products.Single(p => p.GetProperty("externalId").GetInt64() == ids[1]);
        Assert.Equal(43, lamb.GetProperty("stock").GetInt32());
        Assert.Equal(new[] { "Ok", "Low" }, lamb.GetProperty("variants").EnumerateArray().Select(v => v.GetProperty("level").GetString()));
        var gift = products.Single(p => p.GetProperty("externalId").GetInt64() == ids[2]).GetProperty("variants")[0];
        Assert.Equal(("Untracked", JsonValueKind.Null), (gift.GetProperty("level").GetString(), gift.GetProperty("stock").ValueKind));

        // the same store again: nothing new, nothing doubled
        var again = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/sync", null));
        Assert.Equal((0, 3), (again.GetProperty("added").GetInt32(), again.GetProperty("updated").GetInt32()));
        Assert.Equal(3, (await Products()).Count(p => ids.Contains(p.GetProperty("externalId").GetInt64())));

        // a workspace with no store, no credentials, or Shopify saying no
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsync("/api/crm/w/harbourline/commerce/sync", null)).StatusCode);
        Shopify.IsConfigured = false;
        var none = await AsAdmin.PostAsync($"{Ws}/commerce/sync", null);
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Contains("client id and secret", await none.Content.ReadAsStringAsync());
        Shopify.IsConfigured = true;
        Shopify.FailWith = "Shopify refused the Admin API token.";
        var refused = await AsAdmin.PostAsync($"{Ws}/commerce/sync", null);
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Contains("refused the Admin API token", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Stock_is_set_in_the_store_only_if_it_has_not_changed_there()
    {
        var id = NewId();
        Shopify.Catalog.Add(Product(id, "Venison Ears", 12, 299.00m));
        await Json(await AsAdmin.PostAsync($"{Ws}/commerce/sync", null));
        var variant = (await Products()).Single(p => p.GetProperty("externalId").GetInt64() == id).GetProperty("variants")[0];
        var variantId = variant.GetProperty("id").GetString()!;
        var path = $"{Ws}/commerce/variants/{variantId}/stock";

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PutAsJsonAsync(path, new { quantity = 20 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync(path, new { quantity = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync(path, new { quantity = (int?)null })).StatusCode);
        Assert.Empty(Shopify.StockChanges);

        var requestId = Guid.NewGuid().ToString();
        var set = await Json(await AsAdmin.PutAsJsonAsync(path, new { quantity = 20, requestId }));
        Assert.Equal((20, "Ok"), (set.GetProperty("stock").GetInt32(), set.GetProperty("level").GetString()));
        var change = Shopify.StockChanges.Single();
        Assert.Equal((id + 100, FakeShopifyAdmin.LocationId, 20, (int?)12, requestId),
            (change.InventoryItemId, change.LocationId, change.Quantity, change.ChangeFrom, change.IdempotencyKey));

        // someone sold or counted stock in Shopify meanwhile: the store refuses, and GrowthDesk keeps what it had
        Shopify.OnSetStock = _ => new StockSetResult(StockSetOutcome.Stale, "The stock changed in Shopify since GrowthDesk last saw it.");
        var stale = await AsAdmin.PutAsJsonAsync(path, new { quantity = 5 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(20, (await Products()).Single(p => p.GetProperty("externalId").GetInt64() == id).GetProperty("stock").GetInt32());
        Assert.Equal((int?)20, Shopify.StockChanges[^1].ChangeFrom);   // it asked from the level it held after the first change

        // a sample product isn't in the store
        await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/samples", new { kind = "catalog" });
        await Run(DateTime.UtcNow);
        var sample = (await Products()).Single(p => p.GetProperty("externalId").GetInt64() == 9100000001).GetProperty("variants")[0];
        var sampleSet = await AsAdmin.PutAsJsonAsync($"{Ws}/commerce/variants/{sample.GetProperty("id").GetString()}/stock", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Conflict, sampleSet.StatusCode);
        Assert.Contains("Sample products", await sampleSet.Content.ReadAsStringAsync());
        Assert.Equal(2, Shopify.StockChanges.Count);
    }

    [Fact]
    public async Task Stock_webhooks_follow_the_store_location_and_never_go_back_in_time()
    {
        var id = NewId();
        Shopify.Catalog.Add(Product(id, "Bully Stick Bites", 30, 349.00m));
        await Json(await AsAdmin.PostAsync($"{Ws}/commerce/sync", null));
        var item = id + 100;
        var now = DateTime.UtcNow.AddMinutes(1);

        var low = await Json(await Send(Level(item, FakeShopifyAdmin.LocationId, 3, now), "inventory_levels/update"));
        var older = await Json(await Send(Level(item, FakeShopifyAdmin.LocationId, 50, now.AddHours(-1)), "inventory_levels/update"));
        var elsewhere = await Json(await Send(Level(item, FakeShopifyAdmin.LocationId + 1, 80, now.AddMinutes(1)), "inventory_levels/update"));
        var unknown = await Json(await Send(Level(NewId(), FakeShopifyAdmin.LocationId, 9, now), "inventory_levels/update"));
        await Run(DateTime.UtcNow);

        var applied = await Event(low);
        Assert.Equal("Done", applied.GetProperty("status").GetString());
        Assert.Contains("stock 30 to 3. Low on stock", applied.GetProperty("note").GetString());
        Assert.Equal("Skipped", (await Event(older)).GetProperty("status").GetString());
        Assert.Contains("another location", (await Event(elsewhere)).GetProperty("note").GetString());
        Assert.Contains("No product here uses inventory item", (await Event(unknown)).GetProperty("note").GetString());

        var variant = (await Products()).Single(p => p.GetProperty("externalId").GetInt64() == id).GetProperty("variants")[0];
        Assert.Equal((3, "Low"), (variant.GetProperty("stock").GetInt32(), variant.GetProperty("level").GetString()));
        Assert.True((await Json(await AsAdmin.GetAsync($"{Ws}/commerce"))).GetProperty("lowStock").GetInt32() >= 1);

        // a product webhook from before that stock change doesn't put the old level back
        var product = await Json(await Send(ProductJson(id, 30, now.AddMinutes(-30)), "products/update"));
        await Run(DateTime.UtcNow);
        Assert.Equal("Done", (await Event(product)).GetProperty("status").GetString());
        Assert.Equal(3, (await Products()).Single(p => p.GetProperty("externalId").GetInt64() == id).GetProperty("stock").GetInt32());

        // the low-stock level is the workspace's own
        Assert.Equal(HttpStatusCode.Forbidden,
            (await factory.As(Vera, "Viewer").PutAsJsonAsync($"{Ws}/commerce/stock-alert", new { lowStockAt = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync($"{Ws}/commerce/stock-alert", new { lowStockAt = -5 })).StatusCode);
        await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/commerce/stock-alert", new { lowStockAt = 2 }));
        Assert.Equal("Ok", (await Products()).Single(p => p.GetProperty("externalId").GetInt64() == id)
            .GetProperty("variants")[0].GetProperty("level").GetString());
        await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/commerce/stock-alert", new { lowStockAt = 10 }));
    }

    [Fact]
    public async Task A_refunded_line_no_longer_counts_and_totals_stay_per_currency()
    {
        var rupees = NewId();
        var dollars = NewId();
        await Send(OrderJson(rupees, "INR", refundedLine: true), "orders/create");
        await Send(OrderJson(dollars, "USD", refundedLine: false), "orders/create");
        await Run(DateTime.UtcNow);

        var orders = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders"))).EnumerateArray().ToList();
        var inr = orders.Single(o => o.GetProperty("externalId").GetInt64() == rupees);
        Assert.Equal(2, inr.GetProperty("items").GetInt32());   // 2 salmon left; the ski wax was refunded
        var detail = await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders/{inr.GetProperty("id").GetString()}"));
        var last = detail.GetProperty("lines").EnumerateArray().Last();   // removed lines come last
        Assert.Equal(("Ski Wax", 1, 0), (last.GetProperty("title").GetString(), last.GetProperty("quantity").GetInt32(), last.GetProperty("left").GetInt32()));
        Assert.Equal(3, orders.Single(o => o.GetProperty("externalId").GetInt64() == dollars).GetProperty("items").GetInt32());

        // rupees and dollars are never added together; the store's own currency comes first
        var overview = await Json(await AsAdmin.GetAsync($"{Ws}/commerce"));
        var net = overview.GetProperty("netLast30Days").EnumerateArray().ToList();
        var currencies = net.Select(n => n.GetProperty("currency").GetString()).ToList();
        Assert.Equal(currencies.Count, currencies.Distinct().Count());
        Assert.Contains("INR", currencies);
        Assert.Contains("USD", currencies);
        Assert.Equal(overview.GetProperty("currency").GetString(), currencies[0]);
    }

    // ---- helpers ----

    private static ShopifyProduct Product(long id, string title, int? stock, decimal price, int? secondStock = null)
    {
        var variants = new List<ShopifyVariant> { new(id + 1, "Default Title", $"NP-T-{id % 10000}", price, stock, id + 100) };
        if (secondStock is not null) variants.Add(new(id + 2, "Large", $"NP-T-{id % 10000}-L", price * 2, secondStock, id + 200));
        return new ShopifyProduct(id, title, null, "Northpaw Treats", "Dog treats", "active", ["dog"], DateTime.UtcNow.AddDays(-1), variants);
    }

    private async Task<List<JsonElement>> Products() =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/products"))).EnumerateArray().ToList();

    private Task<HttpResponseMessage> Send(string body, string topic)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Hook) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add(CommerceRules.TopicHeader, topic);
        req.Headers.Add(CommerceRules.DeliveryHeader, Guid.NewGuid().ToString());
        req.Headers.Add(CommerceRules.ShopHeader, CommerceSeeder.DemoStore);
        req.Headers.Add(CommerceRules.SignatureHeader, CommerceRules.Sign(Encoding.UTF8.GetBytes(body), CrmFactory.ShopifySecret));
        return factory.CreateClient().SendAsync(req);
    }

    private async Task Run(DateTime now)
    {
        Guid northpaw;
        using (var scope = factory.Services.CreateScope())
            northpaw = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.Where(w => w.Slug == "northpaw").Select(w => w.Id).SingleAsync();
        await factory.Services.GetRequiredService<CommerceProcessor>().RunOnceAsync(now, CancellationToken.None, northpaw);
    }

    private async Task<JsonElement> Event(JsonElement received) =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/events/{received.GetProperty("eventId").GetString()}"))).GetProperty("event");

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static long NewId() => 6_000_000_000_000 + Random.Shared.NextInt64(1, 999_999_999_999);
    private static string Time(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'");

    private static string Level(long item, long location, int available, DateTime at) =>
        $$"""{ "inventory_item_id": {{item}}, "location_id": {{location}}, "available": {{available}}, "updated_at": "{{Time(at)}}" }""";

    private static string ProductJson(long id, int stock, DateTime updated) => $$"""
        { "id": {{id}}, "title": "Bully Stick Bites", "status": "active", "tags": "dog", "updated_at": "{{Time(updated)}}",
          "variants": [ { "id": {{id + 1}}, "title": "Default Title", "price": "349.00", "inventory_quantity": {{stock}}, "inventory_item_id": {{id + 100}} } ] }
        """;

    private static string OrderJson(long id, string currency, bool refundedLine)
    {
        var now = DateTime.UtcNow;
        var wax = refundedLine
            ? $$""", { "id": {{id + 2}}, "title": "Ski Wax", "quantity": 1, "current_quantity": 0, "price": "24.95" }"""
            : $$""", { "id": {{id + 2}}, "title": "Ski Wax", "quantity": 1, "current_quantity": 1, "price": "24.95" }""";
        return $$"""
            { "id": {{id}}, "name": "#C{{id % 10000}}", "email": "cora.vance.{{id}}@example.com", "currency": "{{currency}}",
              "created_at": "{{Time(now.AddMinutes(-2))}}", "updated_at": "{{Time(now)}}",
              "subtotal_price": "50.93", "total_discounts": "0.00", "total_price": "50.93", "financial_status": "paid", "test": true,
              "line_items": [ { "id": {{id + 1}}, "title": "Salmon Crunch Bites", "quantity": 2, "current_quantity": 2, "price": "12.99" }{{wax}} ],
              "refunds": [],
              "customer": { "id": {{id + 3}}, "email": "cora.vance.{{id}}@example.com", "first_name": "Cora", "last_name": "Vance" } }
            """;
    }
}
