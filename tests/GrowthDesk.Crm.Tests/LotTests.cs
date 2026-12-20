using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 19 against the real database: receiving lots, first-expiry-first allocation as orders arrive, change and cancel,
/// the trace from a lot to its customers, the recall and the recall message through the send check. Ids are random per run.
[Collection(CrmCollection.Name)]
public sealed class LotTests : IDisposable
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/northpaw";
    private const string Hook = "/api/hooks/shopify/northpaw";
    private readonly CrmFactory factory;

    public LotTests(CrmFactory factory)
    {
        this.factory = factory;
        factory.Shopify.Reset();
    }

    public void Dispose() => factory.Shopify.Reset();

    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task Orders_take_from_the_lot_that_expires_first_and_give_units_back_on_a_refund_or_cancel()
    {
        var (id, variantId) = await SyncedProductAsync("Rabbit Ear Chews", 40);
        var soon = await Receive(variantId, $"T-SOON-{id % 100000}", 3, Today.AddDays(-20), Today.AddDays(15));
        var later = await Receive(variantId, $"T-LATER-{id % 100000}", 10, Today.AddDays(-2), Today.AddDays(200));
        var expired = await Receive(variantId, $"T-OLD-{id % 100000}", 50, Today.AddDays(-90), Today.AddDays(-1));

        var orderId = NewId();
        var placed = DateTime.UtcNow;
        var first = await Json(await Send(OrderJson(orderId, id, 5, 5, placed, placed), "orders/create"));
        await Run();
        var note = (await Event(first)).GetProperty("note").GetString()!;
        Assert.Contains($"{soon.Code} x3", note);
        Assert.Contains($"{later.Code} x2", note);
        Assert.DoesNotContain(expired.Code, note);
        Assert.Equal((3, 2, 0), (await Allocated(soon.Id), await Allocated(later.Id), await Allocated(expired.Id)));

        // the order's lines show their lots
        var order = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders"))).EnumerateArray()
            .Single(o => o.GetProperty("externalId").GetInt64() == orderId);
        var line = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders/{order.GetProperty("id").GetString()}")))
            .GetProperty("lines")[0];
        Assert.Equal(new[] { soon.Code, later.Code }.OrderBy(c => c, StringComparer.Ordinal),
            line.GetProperty("lots").EnumerateArray().Select(l => l.GetProperty("code").GetString()));

        // the same order again changes nothing
        await Send(OrderJson(orderId, id, 5, 5, placed, placed.AddSeconds(1)), "orders/updated");
        await Run();
        Assert.Equal((3, 2), (await Allocated(soon.Id), await Allocated(later.Id)));

        // 4 refunded: the newest units go back first, so the earliest-expiring lot keeps what it sent
        await Send(OrderJson(orderId, id, 5, 1, placed, placed.AddSeconds(2)), "orders/updated");
        await Run();
        Assert.Equal((1, 0), (await Allocated(soon.Id), await Allocated(later.Id)));

        // cancelled: everything back
        await Send(OrderJson(orderId, id, 5, 1, placed, placed.AddSeconds(3), cancelled: true), "orders/cancelled");
        await Run();
        Assert.Equal((0, 0), (await Allocated(soon.Id), await Allocated(later.Id)));

        // more than the lots hold: the rest is noted, not invented
        var big = await Json(await Send(OrderJson(NewId(), id, 20, 20, DateTime.UtcNow, DateTime.UtcNow), "orders/create"));
        await Run();
        Assert.Contains("7 not from a recorded lot", (await Event(big)).GetProperty("note").GetString());
        var lots = await Lots(variantId);
        Assert.Equal(("Used up", "Expired"), (lots.Single(l => l.GetProperty("id").GetString() == later.Id).GetProperty("state").GetString(),
            lots.Single(l => l.GetProperty("id").GetString() == expired.Id).GetProperty("state").GetString()));
    }

    [Fact]
    public async Task A_recall_finds_the_customers_and_messages_them_through_the_send_check()
    {
        var (id, variantId) = await SyncedProductAsync("Turkey Neck Bites", 25);
        var lot = await Receive(variantId, $"T-RC-{id % 100000}", 12, Today.AddDays(-5), Today.AddDays(120));
        var other = await Receive(variantId, $"T-RC2-{id % 100000}", 12, Today.AddDays(-1), Today.AddDays(300));
        var cora = NewId();
        var dev = NewId();
        await Send(OrderJson(cora, id, 2, 2, DateTime.UtcNow, DateTime.UtcNow, customer: ("Cora", "Vance")), "orders/create");
        await Send(OrderJson(dev, id, 1, 1, DateTime.UtcNow, DateTime.UtcNow, customer: ("Dev", "Rao")), "orders/create");
        await Run();

        var detail = await Json(await AsAdmin.GetAsync($"{Ws}/commerce/lots/{lot.Id}"));
        var trace = detail.GetProperty("trace").EnumerateArray().ToList();
        Assert.Equal(2, trace.Count);
        Assert.Contains(trace, t => t.GetProperty("customer").GetString() == "Cora Vance" && t.GetProperty("quantity").GetInt32() == 2);
        Assert.Contains(trace, t => t.GetProperty("customer").GetString() == "Dev Rao");

        // only a manager recalls, with a reason; the message waits for the recall
        Assert.Equal(HttpStatusCode.Forbidden,
            (await factory.As(Vera, "Viewer").PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/recall", new { reason = "Supplier alert" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/recall", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/notify", new { channel = "Email" })).StatusCode);

        var recalled = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/recall",
            new { reason = "Supplier found a packing fault in this batch." }));
        Assert.Equal("Recalled", recalled.GetProperty("lot").GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/recall", new { reason = "Again, by mistake." })).StatusCode);

        // a recalled lot is never allocated again: the next order takes from the other lot
        var next = await Json(await Send(OrderJson(NewId(), id, 1, 1, DateTime.UtcNow, DateTime.UtcNow), "orders/create"));
        await Run();
        Assert.Contains($"lots {other.Code} x1", (await Event(next)).GetProperty("note").GetString());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/notify", new { channel = "Pigeon" })).StatusCode);
        var sent = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots/{lot.Id}/notify", new { channel = "Email" }));
        Assert.Equal(2, sent.GetProperty("queued").GetInt32() + sent.GetProperty("deferred").GetInt32() + sent.GetProperty("blocked").GetInt32());
        var notices = sent.GetProperty("notices").EnumerateArray().ToList();
        Assert.Equal(2, notices.Count);
        Assert.All(notices, n => Assert.False(string.IsNullOrWhiteSpace(n.GetProperty("reason").GetString())));

        // each message is in the outbox, worded for its customer, with the send check's verdict
        using var scope = factory.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<WorkspaceAccess>();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        access.Set(await db.Workspaces.SingleAsync(w => w.Slug == "northpaw"), null, MemberRole.Manager);
        var bodies = await db.Outbound.Where(o => o.Body.Contains(lot.Code)).Select(o => o.Body).ToListAsync();
        Assert.Equal(2, bodies.Count);
        Assert.Contains(bodies, b => b.StartsWith("Hello Cora, we are recalling Turkey Neck Bites", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Receiving_checks_its_input_and_can_add_the_lot_to_the_store_stock()
    {
        var (id, variantId) = await SyncedProductAsync("Beef Tendon Twists", 30);
        var path = $"{Ws}/commerce/lots";
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsJsonAsync(path,
            new { variantId, supplier = "Coastal", quantity = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync(path, new { variantId, supplier = "Coastal", quantity = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync(path, new { variantId, supplier = "", quantity = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync(path, new { variantId = Guid.NewGuid(), supplier = "C", quantity = 5 })).StatusCode);

        // no lot number typed: SKU and day
        var auto = await Json(await AsAdmin.PostAsJsonAsync(path, new { variantId, supplier = "Coastal Pet Foods", quantity = 5 }));
        Assert.StartsWith($"NP-T-{id % 10000}-{Today:yyMMdd}", auto.GetProperty("code").GetString());
        var code = $"T-DUP-{id % 100000}";
        await Json(await AsAdmin.PostAsJsonAsync(path, new { variantId, code, supplier = "Coastal", quantity = 5 }));
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync(path, new { variantId, code, supplier = "Coastal", quantity = 5 })).StatusCode);

        // added to the store's stock, guarded by the level held
        var added = await Json(await AsAdmin.PostAsJsonAsync(path, new { variantId, supplier = "Coastal", quantity = 24, addToStock = true }));
        Assert.Equal(24, added.GetProperty("received").GetInt32());
        var change = factory.Shopify.StockChanges.Single();
        Assert.Equal((54, (int?)30), (change.Quantity, change.ChangeFrom));
        Assert.StartsWith("growthdesk://lot/", change.Reference);

        // the store refuses: nothing is recorded
        factory.Shopify.OnSetStock = _ => new StockSetResult(StockSetOutcome.Stale, "The stock changed in Shopify since GrowthDesk last saw it.");
        var stale = await AsAdmin.PostAsJsonAsync(path, new { variantId, code = $"T-STALE-{id % 100000}", supplier = "C", quantity = 1, addToStock = true });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.DoesNotContain(await Lots(variantId), l => l.GetProperty("code").GetString() == $"T-STALE-{id % 100000}");
    }

    [Fact]
    public async Task Sample_lots_cover_the_sample_catalogue_once_a_day()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsync($"{Ws}/commerce/lots/samples", null)).StatusCode);
        await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/samples", new { kind = "catalog" });
        await Run();
        await Json(await AsAdmin.PostAsync($"{Ws}/commerce/lots/samples", null));
        var again = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/lots/samples", null));
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        var all = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/lots"))).EnumerateArray().Where(l => l.GetProperty("sample").GetBoolean()).ToList();
        Assert.NotEmpty(all);
        Assert.All(all, l => Assert.Equal("Coastal Pet Foods Ltd", l.GetProperty("supplier").GetString()));

        // a sample product isn't in the store, so its lot can't be added to the store's stock
        var variantId = all[0].GetProperty("variantId").GetString();
        var res = await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots", new { variantId, supplier = "C", quantity = 1, addToStock = true });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("Sample products", await res.Content.ReadAsStringAsync());
    }

    // ---- helpers ----

    private sealed record Received(string Id, string Code);

    private async Task<(long Id, string VariantId)> SyncedProductAsync(string title, int stock)
    {
        var id = NewId();
        factory.Shopify.Catalog.Add(new ShopifyProduct(id, title, null, "Northpaw Treats", "Dog treats", "active", ["dog"], DateTime.UtcNow.AddDays(-1),
            [new ShopifyVariant(id + 1, "Default Title", $"NP-T-{id % 10000}", 299.00m, stock, id + 100)]));
        await Json(await AsAdmin.PostAsync($"{Ws}/commerce/sync", null));
        var products = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/products"))).EnumerateArray();
        var variant = products.Single(p => p.GetProperty("externalId").GetInt64() == id).GetProperty("variants")[0];
        return (id, variant.GetProperty("id").GetString()!);
    }

    private async Task<Received> Receive(string variantId, string code, int quantity, DateOnly receivedOn, DateOnly bestBefore)
    {
        var lot = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/lots",
            new { variantId, code, supplier = "Coastal Pet Foods Ltd", quantity, receivedOn, bestBefore }));
        return new Received(lot.GetProperty("id").GetString()!, lot.GetProperty("code").GetString()!);
    }

    private async Task<List<JsonElement>> Lots(string variantId) =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/lots?variantId={variantId}"))).EnumerateArray().ToList();

    private async Task<int> Allocated(string lotId) =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/lots/{lotId}"))).GetProperty("lot").GetProperty("allocated").GetInt32();

    private Task<HttpResponseMessage> Send(string body, string topic)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Hook) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add(CommerceRules.TopicHeader, topic);
        req.Headers.Add(CommerceRules.DeliveryHeader, Guid.NewGuid().ToString());
        req.Headers.Add(CommerceRules.ShopHeader, CommerceSeeder.DemoStore);
        req.Headers.Add(CommerceRules.SignatureHeader, CommerceRules.Sign(Encoding.UTF8.GetBytes(body), CrmFactory.ShopifySecret));
        return factory.CreateClient().SendAsync(req);
    }

    private async Task Run()
    {
        Guid northpaw;
        using (var scope = factory.Services.CreateScope())
            northpaw = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.Where(w => w.Slug == "northpaw").Select(w => w.Id).SingleAsync();
        await factory.Services.GetRequiredService<CommerceProcessor>().RunOnceAsync(DateTime.UtcNow, CancellationToken.None, northpaw);
    }

    private async Task<JsonElement> Event(JsonElement received) =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/events/{received.GetProperty("eventId").GetString()}"))).GetProperty("event");

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static long NewId() => 7_000_000_000_000 + Random.Shared.NextInt64(1, 999_999_999_999);
    private static string Time(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'");

    private static string OrderJson(long id, long productId, int quantity, int left, DateTime placed, DateTime updated, bool cancelled = false,
        (string First, string Last)? customer = null)
    {
        var (first, last) = customer ?? ("Cora", "Vance");
        var email = $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}.{id}@example.com";
        var cancel = cancelled ? $$""", "cancelled_at": "{{Time(updated)}}" """ : "";
        return $$"""
            { "id": {{id}}, "name": "#L{{id % 10000}}", "email": "{{email}}", "currency": "INR",
              "created_at": "{{Time(placed)}}", "updated_at": "{{Time(updated)}}"{{cancel}},
              "subtotal_price": "299.00", "total_discounts": "0.00", "total_price": "299.00", "financial_status": "paid", "test": true,
              "line_items": [ { "id": {{id + 1}}, "product_id": {{productId}}, "variant_id": {{productId + 1}}, "sku": "NP-T-{{productId % 10000}}",
                                "title": "Treats", "quantity": {{quantity}}, "current_quantity": {{left}}, "price": "299.00" } ],
              "refunds": [],
              "customer": { "id": {{id + 3}}, "email": "{{email}}", "first_name": "{{first}}", "last_name": "{{last}}" } }
            """;
    }
}
