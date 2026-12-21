using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 21 against the real database: sample suggestions found by the rules (and none for a product low on stock), approving and
/// rejecting with their limits, a real product's suggestion going live through the (fake) Admin API and counting the orders that
/// use its code, and the AI wording a suggestion within the rules' limits. Each test starts with no suggestions in Northpaw.
[Collection(CrmCollection.Name)]
public sealed class DiscountTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/northpaw";
    private const string Hook = "/api/hooks/shopify/northpaw";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private HttpClient AsVera => factory.As(Vera, "Viewer");

    [Fact]
    public async Task Samples_make_three_suggestions_and_approving_one_never_reaches_Shopify()
    {
        await Reset();
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsync($"{Ws}/commerce/suggestions/samples", null)).StatusCode);
        var run = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/suggestions/samples", null));
        Assert.Equal(3, run.GetProperty("made").GetInt32());
        Assert.Contains(Lines(run), l => l.StartsWith("Calming Chamomile Chews: low on stock (8)"));

        var list = await List(AsVera);   // a viewer reads them
        var salmon = list.Single(s => s.GetProperty("code").GetString() == "CLEAR-SALMON");
        Assert.Equal(("Expiring", 25, 10, "rules", "Pending", true), (salmon.GetProperty("kind").GetString(), salmon.GetProperty("percent").GetInt32(),
            salmon.GetProperty("days").GetInt32(), salmon.GetProperty("by").GetString(), salmon.GetProperty("status").GetString(),
            salmon.GetProperty("sample").GetBoolean()));
        Assert.Contains("leaving 53", salmon.GetProperty("reason").GetString());
        Assert.Equal("AI is off: no AI provider and key are set.", salmon.GetProperty("note").GetString());
        var peanut = list.Single(s => s.GetProperty("code").GetString() == "SAVE-PEANUT");
        Assert.Equal(("Overstock", 15, 14), (peanut.GetProperty("kind").GetString(), peanut.GetProperty("percent").GetInt32(), peanut.GetProperty("days").GetInt32()));
        var chicken = list.Single(s => s.GetProperty("code").GetString() == "TREAT-CHICKEN");
        Assert.Equal(("Slowing", 10, 7), (chicken.GetProperty("kind").GetString(), chicken.GetProperty("percent").GetInt32(), chicken.GetProperty("days").GetInt32()));

        // approving: the limits, then a sample is approved without going to Shopify
        var salmonId = salmon.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { percent = 40 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { days = 11 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { code = "BAD CODE" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { code = "SAVE-PEANUT" })).StatusCode);
        var approved = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { percent = 20 }));
        var row = approved.GetProperty("suggestion");
        Assert.Equal(("Manual", 20, true, "Sample: not sent to Shopify."), (row.GetProperty("status").GetString(), row.GetProperty("percent").GetInt32(),
            row.GetProperty("running").GetBoolean(), row.GetProperty("reviewNote").GetString()));
        Assert.Empty(factory.Shopify.Discounts);
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{salmonId}/approve", new { })).StatusCode);

        var rejected = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{peanut.GetProperty("id").GetString()}/reject",
            new { note = "Not this week" }));
        Assert.Equal(("Rejected", "Not this week"), (rejected.GetProperty("status").GetString(), rejected.GetProperty("reviewNote").GetString()));

        // pressing again makes nothing new: one running, one waiting, one resting after a no
        var again = await Json(await AsAdmin.PostAsync($"{Ws}/commerce/suggestions/samples", null));
        Assert.Equal(0, again.GetProperty("made").GetInt32());
        var lines = Lines(again);
        Assert.Contains(lines, l => l == "Salmon Crunch Bites: already has a suggestion running.");
        Assert.Contains(lines, l => l == "Chicken Jerky Strips: already has a suggestion waiting.");
        Assert.Contains(lines, l => l.StartsWith("Peanut Butter Pup Cookies: a suggestion was turned down"));
    }

    [Fact]
    public async Task A_real_suggestion_goes_live_in_Shopify_and_counts_the_orders_that_use_its_code()
    {
        await Reset();
        var pid = NewId();
        var title = $"Overstock Check {pid % 100000}";
        await Json(await Send(ProductJson(pid, title, 500, "999.00"), "products/create"));
        await Run();

        // the run takes the most stock at risk first, five at a time: run until this product's turn comes
        JsonElement mine = default;
        for (var i = 0; i < 10 && mine.ValueKind == JsonValueKind.Undefined; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsync($"{Ws}/commerce/suggestions/find", null)).StatusCode);
            await Json(await AsAdmin.PostAsync($"{Ws}/commerce/suggestions/find", null));
            mine = (await List(AsAdmin)).FirstOrDefault(s => s.GetProperty("productTitle").GetString() == title);
        }
        Assert.NotEqual(JsonValueKind.Undefined, mine.ValueKind);
        Assert.Equal(("Overstock", 15, 500, 0, false), (mine.GetProperty("kind").GetString(), mine.GetProperty("percent").GetInt32(),
            mine.GetProperty("stock").GetInt32(), mine.GetProperty("sold30").GetInt32(), mine.GetProperty("sample").GetBoolean()));
        var code = mine.GetProperty("code").GetString()!;
        Assert.StartsWith("SAVE-OVERSTOC", code);
        var id = mine.GetProperty("id").GetString();

        // Shopify says no: it stays waiting, with Shopify's reason
        factory.Shopify.OnCreateDiscount = _ => new DiscountResult(false, null, "Shopify: Code must be unique.");
        var refused = await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{id}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Code must be unique", await refused.Content.ReadAsStringAsync());
        Assert.Equal("Pending", (await List(AsAdmin)).Single(s => s.GetProperty("id").GetString() == id).GetProperty("status").GetString());

        // then yes: live, as approved (12% for 3 days)
        factory.Shopify.OnCreateDiscount = null;
        var approved = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/suggestions/{id}/approve", new { percent = 12, days = 3 }));
        var row = approved.GetProperty("suggestion");
        Assert.Equal(("Live", true), (row.GetProperty("status").GetString(), row.GetProperty("running").GetBoolean()));
        Assert.StartsWith("gid://shopify/DiscountCodeNode/", row.GetProperty("shopifyDiscountId").GetString());
        Assert.Contains("is live in Shopify", approved.GetProperty("message").GetString());
        var sent = factory.Shopify.Discounts.Last();
        Assert.Equal((code, 12, pid, 3.0), (sent.Code, sent.Percent, sent.ProductId, (sent.EndsAt - sent.StartsAt).TotalDays));
        Assert.Contains("12% off", sent.Title);

        // an order with the code (typed in lower case) counts towards it
        var orderId = NewId();
        await Json(await Send(OrderJson(orderId, DateTime.UtcNow, "176.00", "24.00", code.ToLowerInvariant()), "orders/create"));
        await Run();
        row = (await List(AsAdmin)).Single(s => s.GetProperty("id").GetString() == id);
        Assert.Equal((1, 176.00m, 24.00m), (row.GetProperty("orders").GetInt32(), row.GetProperty("sales").GetDecimal(), row.GetProperty("given").GetDecimal()));

        // the product goes again, so later runs don't find it
        await Json(await Send($$"""{ "id": {{pid}} }""", "products/delete"));
        await Run();
    }

    private static readonly ScriptedChatClient Chat = new("Scripted", p => p.Contains("Code: ")
        ? """{"percent": 40, "days": 60, "reason": "Far more in stock than is selling.", "pitch": "Stock up on your dog's favourites!"}"""
        : ScriptedChatClient.Default(p));
    private static WebApplicationFactory<Program>? aiHost;

    [Fact]
    public async Task With_AI_on_the_model_words_the_suggestion_within_the_rules_limits()
    {
        await Reset();
        aiHost ??= factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IChatClient>(Chat)));
        var client = aiHost.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CrmFactory.TokenFor(Admin, "Admin"));
        var run = await Json(await client.PostAsync($"{Ws}/commerce/suggestions/samples", null));
        Assert.Equal(3, run.GetProperty("made").GetInt32());

        var peanut = (await List(AsAdmin)).Single(s => s.GetProperty("code").GetString() == "SAVE-PEANUT");
        Assert.Equal(("ai", "Scripted script-1", 15, 20, 30), (peanut.GetProperty("by").GetString(), peanut.GetProperty("model").GetString(),
            peanut.GetProperty("rulePercent").GetInt32(), peanut.GetProperty("percent").GetInt32(), peanut.GetProperty("days").GetInt32()));
        Assert.Equal("Far more in stock than is selling.", peanut.GetProperty("reason").GetString());
        Assert.Equal("Stock up on your dog's favourites! Code: SAVE-PEANUT", peanut.GetProperty("pitch").GetString());
        var salmon = (await List(AsAdmin)).Single(s => s.GetProperty("code").GetString() == "CLEAR-SALMON");
        Assert.Equal((30, 10), (salmon.GetProperty("percent").GetInt32(), salmon.GetProperty("days").GetInt32()));   // capped at 30%, ends before the date

        var prompts = Chat.Prompts.Where(p => p.Contains("Code: ")).ToList();
        Assert.Contains(prompts, p => p.Contains("Product: Peanut Butter Pup Cookies") && p.Contains("In stock: 220"));
        Assert.DoesNotContain(prompts, p => p.Contains('@'));
    }

    // ---- helpers ----

    /// No suggestions in Northpaw, the sample catalogue as it ships, and no Admin API calls remembered.
    private async Task Reset()
    {
        factory.Shopify.Reset();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var northpaw = await db.Workspaces.Where(w => w.Slug == "northpaw").Select(w => w.Id).SingleAsync();
            await db.DiscountSuggestions.IgnoreQueryFilters().Where(s => s.WorkspaceId == northpaw).ExecuteDeleteAsync();
        }
        await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/commerce/samples", new { kind = "catalog" }));
        await Run();
    }

    private async Task<List<JsonElement>> List(HttpClient client) =>
        (await Json(await client.GetAsync($"{Ws}/commerce/suggestions"))).EnumerateArray().ToList();

    private static List<string> Lines(JsonElement run) => run.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!).ToList();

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

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static long NewId() => 7_000_000_000_000 + Random.Shared.NextInt64(1, 999_999_999_999);
    private static string Time(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'");

    private static string ProductJson(long id, string title, int stock, string price) => $$"""
        { "id": {{id}}, "title": "{{title}}", "handle": "overstock-check-{{id}}", "vendor": "Northpaw Treats", "product_type": "Dog treats",
          "status": "active", "tags": "", "updated_at": "{{Time(DateTime.UtcNow)}}",
          "variants": [ { "id": {{id + 1}}, "product_id": {{id}}, "title": "Default", "sku": "OC-{{id % 100000}}", "price": "{{price}}",
                          "inventory_quantity": {{stock}}, "inventory_item_id": {{id + 2}} } ] }
        """;

    private static string OrderJson(long id, DateTime placed, string total, string discounts, string code) => $$"""
        { "id": {{id}}, "name": "#D{{id % 10000}}", "email": "buyer.{{id}}@example.com", "currency": "INR",
          "created_at": "{{Time(placed)}}", "updated_at": "{{Time(placed)}}",
          "subtotal_price": "{{total}}", "total_discounts": "{{discounts}}", "total_price": "{{total}}", "financial_status": "paid", "test": true,
          "discount_codes": [ { "code": "{{code}}", "amount": "{{discounts}}", "type": "percentage" } ],
          "line_items": [ { "id": {{id + 1}}, "title": "Treat box", "quantity": 1, "current_quantity": 1, "price": "200.00" } ],
          "refunds": [],
          "customer": { "id": {{id + 3}}, "email": "buyer.{{id}}@example.com", "first_name": "Buyer", "last_name": "{{id % 1000}}" } }
        """;
}
