using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 20 against the real database: reps and their codes, commissions that follow refunds and cancellations and stay put
/// once paid, wholesale accounts with a learned reorder rhythm, the reorder alert and reminder, and the samples.
[Collection(CrmCollection.Name)]
public sealed class WholesaleTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/northpaw";
    private const string Hook = "/api/hooks/shopify/northpaw";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private HttpClient AsVera => factory.As(Vera, "Viewer");

    [Fact]
    public async Task A_rep_code_earns_a_commission_that_follows_refunds_and_stays_put_once_paid()
    {
        var code = $"T{Random.Shared.Next(100000, 999999)}";
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Ws}/commerce/reps",
            new { name = "Riya Test", code, commissionPercent = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps",
            new { name = "Riya Test", code = "NO SPACES", commissionPercent = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps",
            new { name = "Riya Test", code, commissionPercent = 75 })).StatusCode);
        var rep = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps", new { name = "Riya Test", code = code.ToLowerInvariant(), commissionPercent = 10 }));
        var repId = rep.GetProperty("id").GetString()!;
        Assert.Equal(code, rep.GetProperty("code").GetString());
        Assert.EndsWith($"/discount/{code}?redirect=%2F", rep.GetProperty("link").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps",
            new { name = "Someone Else", code, commissionPercent = 5 })).StatusCode);

        // an order with the code, typed in lower case at checkout
        var orderId = NewId();
        var placed = DateTime.UtcNow;
        var created = await Json(await Send(OrderJson(orderId, Email(orderId), placed, placed, "200.00", code.ToLowerInvariant()), "orders/create"));
        await Run();
        Assert.Contains($"commission {code} 20.00", (await Event(created)).GetProperty("note").GetString());
        var c = (await Commissions(repId)).Single();
        Assert.Equal(("Pending", 20.00m, $"code {code}", 200.00m), (c.GetProperty("status").GetString(), c.GetProperty("amount").GetDecimal(),
            c.GetProperty("via").GetString(), c.GetProperty("basis").GetDecimal()));

        // a refund lowers it; a rate change later doesn't rewrite it
        await Send(RefundJson(NewId(), orderId, "50.00"), "refunds/create");
        await Run();
        Assert.Equal(15.00m, (await Commissions(repId)).Single().GetProperty("amount").GetDecimal());
        await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/commerce/reps/{repId}", new { name = "Riya Test", code, commissionPercent = 12 }));
        await Send(OrderJson(orderId, Email(orderId), placed, placed.AddSeconds(5), "200.00", code), "orders/updated");
        await Run();
        Assert.Equal((15.00m, 10.00m), ((await Commissions(repId)).Single().GetProperty("amount").GetDecimal(),
            (await Commissions(repId)).Single().GetProperty("percent").GetDecimal()));

        // paid: it stays put, and a later refund is noted, not applied
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Ws}/commerce/commissions/pay", new { ids = new[] { c.GetProperty("id").GetString() } })).StatusCode);
        var pay = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/commissions/pay", new { ids = new[] { c.GetProperty("id").GetString() } }));
        Assert.Equal(1, pay.GetProperty("paid").GetInt32());
        await Send(RefundJson(NewId(), orderId, "50.00"), "refunds/create");
        await Run();
        var paid = (await Commissions(repId)).Single();
        Assert.Equal(("Paid", 15.00m), (paid.GetProperty("status").GetString(), paid.GetProperty("amount").GetDecimal()));
        Assert.Contains("would now earn 10.00", paid.GetProperty("note").GetString());   // 100 left at the 10% it was earned at
        var again = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/commissions/pay", new { ids = new[] { c.GetProperty("id").GetString() } }));
        Assert.Equal((0, 1), (again.GetProperty("paid").GetInt32(), again.GetProperty("skipped").GetInt32()));

        // a cancelled order earns nothing
        var cancelId = NewId();
        await Send(OrderJson(cancelId, Email(cancelId), placed, placed, "80.00", code), "orders/create");
        await Run();
        await Send(OrderJson(cancelId, Email(cancelId), placed, placed.AddSeconds(5), "80.00", code, cancelled: true), "orders/cancelled");
        await Run();
        var voided = (await Commissions(repId)).Single(x => x.GetProperty("orderId").GetString() != c.GetProperty("orderId").GetString());
        Assert.Equal(("Void", 0m), (voided.GetProperty("status").GetString(), voided.GetProperty("amount").GetDecimal()));

        var row = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/reps"))).EnumerateArray().Single(r => r.GetProperty("id").GetString() == repId);
        Assert.Equal(1, row.GetProperty("orders").GetInt32());   // the void one doesn't count
    }

    [Fact]
    public async Task A_wholesale_account_learns_its_rhythm_alerts_once_and_credits_its_rep()
    {
        var code = $"W{Random.Shared.Next(100000, 999999)}";
        var rep = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps", new { name = "Account Rep", code, commissionPercent = 5 }));
        var repId = rep.GetProperty("id").GetString()!;
        var buyer = NewId();
        var email = Email(buyer);
        var now = DateTime.UtcNow;
        foreach (var daysAgo in new[] { 44, 30, 16 })
            await Send(OrderJson(NewId(), email, now.AddDays(-daysAgo), now.AddDays(-daysAgo), "120.00"), "orders/create");
        await Run();

        var candidate = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/wholesale/candidates"))).EnumerateArray()
            .Single(x => x.GetProperty("email").GetString() == email);
        Assert.Equal(3, candidate.GetProperty("orders").GetInt32());
        var contactId = candidate.GetProperty("contactId").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Ws}/commerce/wholesale", new { contactId, businessName = "Test Pets" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/wholesale",
            new { contactId, businessName = "Test Pets", reorderEveryDays = 0 })).StatusCode);
        var account = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/wholesale", new { contactId, businessName = "Test Pets", repId, terms = "Net 30" }));
        Assert.Equal(("Overdue", 14, true, 3), (account.GetProperty("state").GetString(), account.GetProperty("everyDays").GetInt32(),
            account.GetProperty("learned").GetBoolean(), account.GetProperty("orders").GetInt32()));
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/wholesale", new { contactId, businessName = "Again" })).StatusCode);

        // the alert goes once per due date
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsync($"{Ws}/commerce/wholesale/check", null)).StatusCode);
        var first = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/wholesale/check", null));
        Assert.True(first.GetProperty("alerted").GetInt32() >= 1);
        Assert.Contains("Test Pets", first.GetProperty("summary").GetString());
        var second = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/wholesale/check", null));
        Assert.DoesNotContain("Test Pets", second.GetProperty("summary").GetString());

        // the reminder goes through the send check: no consent on record, so it is blocked
        var accountId = account.GetProperty("id").GetString();
        var remind = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/wholesale/{accountId}/remind", new { channel = "Email" }));
        Assert.Equal("Blocked", remind.GetProperty("verdict").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/wholesale/{accountId}/remind", new { channel = "Fax" })).StatusCode);

        // the next order (no code) credits the account's rep, and the account is Ok again
        var next = NewId();
        var applied = await Json(await Send(OrderJson(next, email, now, now, "300.00"), "orders/create"));
        await Run();
        Assert.Contains($"commission {code} 15.00", (await Event(applied)).GetProperty("note").GetString());
        Assert.Equal("account", (await Commissions(repId)).Single().GetProperty("via").GetString());
        var after = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/wholesale"))).EnumerateArray().Single(a => a.GetProperty("id").GetString() == accountId);
        Assert.Equal("Ok", after.GetProperty("state").GetString());

        // a rhythm set by hand wins
        var set = await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/commerce/wholesale/{accountId}",
            new { businessName = "Test Pets", repId, reorderEveryDays = 7, active = true }));
        Assert.Equal((7, false), (set.GetProperty("everyDays").GetInt32(), set.GetProperty("learned").GetBoolean()));
    }

    [Fact]
    public async Task The_samples_make_reps_accounts_and_orders_and_can_be_pressed_again()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsync($"{Ws}/commerce/wholesale/samples", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsync("/api/crm/w/harbourline/commerce/wholesale/samples", null)).StatusCode);
        await Json(await AsAdmin.PostAsync($"{Ws}/commerce/wholesale/samples", null));
        var again = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/wholesale/samples", null));
        Assert.Equal((0, 1), (again.GetProperty("accounts").GetInt32(), again.GetProperty("orders").GetInt32()));

        var accounts = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/wholesale"))).EnumerateArray().ToList();
        var harbour = accounts.Single(a => a.GetProperty("businessName").GetString() == "Harbour Pet Supplies");
        Assert.Equal(("Overdue", 14, true, "Riya Sharma"), (harbour.GetProperty("state").GetString(), harbour.GetProperty("everyDays").GetInt32(),
            harbour.GetProperty("learned").GetBoolean(), harbour.GetProperty("rep").GetString()));
        var paws = accounts.Single(a => a.GetProperty("businessName").GetString() == "Paws & Co Grooming");
        Assert.Equal((30, false), (paws.GetProperty("everyDays").GetInt32(), paws.GetProperty("learned").GetBoolean()));

        var reps = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/reps"))).EnumerateArray().ToList();
        var riya = reps.Single(r => r.GetProperty("code").GetString() == "RIYA10");
        var dev = reps.Single(r => r.GetProperty("code").GetString() == "DEV8");
        Assert.True(riya.GetProperty("orders").GetInt32() >= 3);   // Harbour's orders, by account
        Assert.True(dev.GetProperty("orders").GetInt32() >= 3);    // Paws' order by account, and the shop orders by code
        Assert.Contains((await Commissions(dev.GetProperty("id").GetString()!)), c => c.GetProperty("via").GetString() == "code DEV8");

        // Meera said yes to email in the store, so her reminder is queued
        var remind = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/wholesale/{harbour.GetProperty("id").GetString()}/remind",
            new { channel = "Email" }));
        Assert.Equal("Allowed", remind.GetProperty("verdict").GetString());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(await db.Workspaces.SingleAsync(w => w.Slug == "northpaw"), null, MemberRole.Manager);
        Assert.True(await db.Outbound.AnyAsync(o => o.Body.StartsWith("Hello Meera, it has been") && o.Body.Contains("Harbour Pet Supplies")));
    }

    // ---- helpers ----

    private async Task<List<JsonElement>> Commissions(string repId) =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/commissions?repId={repId}"))).EnumerateArray().ToList();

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

    [Fact]
    public async Task A_commission_is_earned_on_goods_only_and_a_shipping_refund_leaves_it_alone()
    {
        var code = $"G{Random.Shared.Next(100000, 999999)}";
        var repId = (await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps", new { name = "Goods Test", code, commissionPercent = 10 })))
            .GetProperty("id").GetString()!;
        var orderId = NewId();
        var placed = DateTime.UtcNow;
        await Send(OrderJson(orderId, Email(orderId), placed, placed, "200.00", code, shipping: "79.00"), "orders/create");
        await Run();
        var c = (await Commissions(repId)).Single();
        Assert.Equal((200.00m, 20.00m), (c.GetProperty("basis").GetDecimal(), c.GetProperty("amount").GetDecimal()));   // not 279

        // shipping given back: the goods are untouched, so is the commission
        await Send($$"""{ "id": {{NewId()}}, "order_id": {{orderId}}, "refund_line_items": [], "order_adjustments": [ { "kind": "shipping_refund", "amount": "-79.00" } ], "transactions": [ { "kind": "refund", "status": "success", "amount": "79.00" } ] }""", "refunds/create");
        await Run();
        Assert.Equal(20.00m, (await Commissions(repId)).Single().GetProperty("amount").GetDecimal());

        // goods given back: the commission follows
        await Send($$"""{ "id": {{NewId()}}, "order_id": {{orderId}}, "refund_line_items": [ { "quantity": 1, "subtotal": "50.00" } ], "transactions": [ { "kind": "refund", "status": "success", "amount": "50.00" } ] }""", "refunds/create");
        await Run();
        Assert.Equal(15.00m, (await Commissions(repId)).Single().GetProperty("amount").GetDecimal());

        var row = (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/orders?take=300"))).EnumerateArray()
            .First(o => o.GetProperty("externalId").GetInt64() == orderId);
        Assert.Equal((279.00m, 129.00m, 150.00m), (row.GetProperty("total").GetDecimal(), row.GetProperty("refunded").GetDecimal(),
            row.GetProperty("goods").GetDecimal()));
    }

    [Fact]
    public async Task The_day23_recheck_puts_pending_commissions_on_goods_and_leaves_paid_ones_alone()
    {
        var code = $"R{Random.Shared.Next(100000, 999999)}";
        var repId = Guid.Parse((await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/reps", new { name = "Recheck Test", code, commissionPercent = 10 })))
            .GetProperty("id").GetString()!);
        var orderId = NewId();
        var placed = DateTime.UtcNow;
        await Send(OrderJson(orderId, Email(orderId), placed, placed, "200.00", code, shipping: "79.00"), "orders/create");
        await Run();

        // as an old commission would be: worked out on the total, shipping and all
        async Task Set(CommissionStatus status, decimal basis, decimal amount)
        {
            using var scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CrmDb>().Commissions.IgnoreQueryFilters().Where(x => x.RepId == repId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, status).SetProperty(x => x.Basis, basis).SetProperty(x => x.Amount, amount));
        }
        async Task<(CommissionStatus, decimal, decimal)> Read()
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var c = await db.Commissions.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.RepId == repId);
            return (c.Status, c.Basis, c.Amount);
        }
        async Task Recheck()
        {
            using var scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CrmDb>().Database
                .ExecuteSqlRawAsync(GrowthDesk.Crm.Api.Data.Migrations.Day23PendingCommissionGoods.Sql);
        }

        await Set(CommissionStatus.Pending, 279.00m, 27.90m);
        await Recheck();
        Assert.Equal((CommissionStatus.Pending, 200.00m, 20.00m), await Read());

        await Set(CommissionStatus.Paid, 279.00m, 27.90m);   // paid out already: stays as it was
        await Recheck();
        Assert.Equal((CommissionStatus.Paid, 279.00m, 27.90m), await Read());
    }

    private async Task<JsonElement> Event(JsonElement received) =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/commerce/events/{received.GetProperty("eventId").GetString()}"))).GetProperty("event");

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static long NewId() => 8_000_000_000_000 + Random.Shared.NextInt64(1, 999_999_999_999);
    private static string Email(long id) => $"buyer.{id}@example.com";
    private static string Time(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'");

    private static string Plus(string a, string b) => (decimal.Parse(a, System.Globalization.CultureInfo.InvariantCulture)
        + decimal.Parse(b, System.Globalization.CultureInfo.InvariantCulture)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private static string RefundJson(long id, long orderId, string amount) =>
        $$"""{ "id": {{id}}, "order_id": {{orderId}}, "transactions": [ { "kind": "refund", "status": "success", "amount": "{{amount}}" } ] }""";

    private static string OrderJson(long id, string email, DateTime placed, DateTime updated, string total, string? code = null, bool cancelled = false,
        string shipping = "0.00")
    {
        var codes = code is null ? "[]" : $$"""[ { "code": "{{code}}", "amount": "0.00", "type": "percentage" } ]""";
        var cancel = cancelled ? $$""", "cancelled_at": "{{Time(updated)}}" """ : "";
        return $$"""
            { "id": {{id}}, "name": "#R{{id % 10000}}", "email": "{{email}}", "currency": "INR",
              "created_at": "{{Time(placed)}}", "updated_at": "{{Time(updated)}}"{{cancel}},
              "subtotal_price": "{{total}}", "total_discounts": "0.00", "total_price": "{{Plus(total, shipping)}}", "financial_status": "paid", "test": true,
              "discount_codes": {{codes}},
              "line_items": [ { "id": {{id + 1}}, "title": "Trade box", "quantity": 1, "current_quantity": 1, "price": "{{total}}" } ],
              "refunds": [],
              "customer": { "id": {{id + 3}}, "email": "{{email}}", "first_name": "Buyer", "last_name": "{{id % 1000}}" } }
            """;
    }
}
