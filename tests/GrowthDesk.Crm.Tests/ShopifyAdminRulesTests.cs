using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;

namespace GrowthDesk.Crm.Tests;

/// Day 18: the Admin API's documents and readers, stock levels and the new webhook fields, on their own (no HTTP, no
/// database). The answers are shaped like Shopify's GraphQL Admin API 2026-10.
public sealed class ShopifyAdminRulesTests
{
    private static JsonElement Data(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void The_shop_answer_gives_its_name_currency_and_active_locations()
    {
        var shop = ShopifyGraph.Shop(Data("""
            { "shop": { "name": "Northpaw Treats", "currencyCode": "inr", "myshopifyDomain": "northpaw-treats-demo.myshopify.com" },
              "primary": { "legacyResourceId": "81234567890" },
              "locations": { "nodes": [
                { "legacyResourceId": "81234567890", "name": "Shop location", "isActive": true },
                { "legacyResourceId": "81234567891", "name": "Old warehouse", "isActive": false } ] } }
            """));
        Assert.Equal(("Northpaw Treats", "INR", "northpaw-treats-demo.myshopify.com"), (shop.Name, shop.Currency, shop.Domain));
        Assert.Equal(new[] { (81234567890L, true), (81234567891L, false) }, shop.Locations.Select(l => (l.Id, l.Active)));
        Assert.Equal(81234567890L, shop.PrimaryLocationId);
        Assert.Contains("primary: location", ShopifyGraph.ShopQuery);
    }

    [Fact]
    public void A_products_page_reads_variants_prices_stock_and_the_next_cursor()
    {
        var page = ShopifyGraph.Products(Data("""
            { "products": {
                "pageInfo": { "hasNextPage": true, "endCursor": "eyJsYXN0X2lkIjo5fQ==" },
                "nodes": [
                  { "legacyResourceId": "11431471644839", "title": "The Hidden Snowboard", "handle": "the-hidden-snowboard",
                    "vendor": "Snowboard Vendor", "productType": "snowboard", "status": "ACTIVE", "tags": ["Winter", "Sport", " "],
                    "updatedAt": "2026-12-20T08:15:00Z",
                    "variants": { "nodes": [
                      { "legacyResourceId": "47000000000001", "title": "Default Title", "sku": "", "price": "950.25",
                        "inventoryQuantity": 49, "inventoryItem": { "legacyResourceId": "49000000000001", "tracked": true } } ] } },
                  { "legacyResourceId": "11431471600000", "title": "Gift Card", "status": "DRAFT", "tags": [], "updatedAt": null,
                    "variants": { "nodes": [
                      { "legacyResourceId": "47000000000002", "title": "$10", "sku": "GIFT-10", "price": "10.00",
                        "inventoryQuantity": 0, "inventoryItem": { "legacyResourceId": "49000000000002", "tracked": false } } ] } } ] } }
            """));
        Assert.Equal("eyJsYXN0X2lkIjo5fQ==", page.NextCursor);
        var board = page.Products[0];
        Assert.Equal((11431471644839L, "active", (string?)"snowboard", (DateTime?)new DateTime(2026, 12, 20, 8, 15, 0, DateTimeKind.Utc)),
            (board.Id, board.Status, board.ProductType, board.UpdatedAt));
        Assert.Equal(new[] { "Winter", "Sport" }, board.Tags);
        var v = board.Variants.Single();
        Assert.Equal((47000000000001L, (string?)null, 950.25m, (int?)49, (long?)49000000000001L), (v.Id, v.Sku, v.Price, v.InventoryQuantity, v.InventoryItemId));
        // an item Shopify doesn't track has no stock level, not a level of 0
        Assert.Null(page.Products[1].Variants.Single().InventoryQuantity);
        Assert.Equal("draft", page.Products[1].Status);
    }

    [Fact]
    public void The_last_products_page_has_no_cursor()
    {
        var page = ShopifyGraph.Products(Data("""{ "products": { "pageInfo": { "hasNextPage": false, "endCursor": "abc" }, "nodes": [] } }"""));
        Assert.Null(page.NextCursor);
        Assert.Empty(page.Products);
    }

    [Fact]
    public void A_stock_change_sends_ids_as_gids_and_the_level_last_seen()
    {
        var change = new StockChange(49000000000001, 81234567890, 20, 12, "6f1c2a8e-0000-4000-8000-000000000001", "growthdesk://stock/1");
        var json = JsonSerializer.Serialize(ShopifyGraph.StockVariables(change));
        Assert.Contains("\"inventoryItemId\":\"gid://shopify/InventoryItem/49000000000001\"", json);
        Assert.Contains("\"locationId\":\"gid://shopify/Location/81234567890\"", json);
        Assert.Contains("\"quantity\":20", json);
        Assert.Contains("\"changeFromQuantity\":12", json);
        Assert.Contains("\"name\":\"available\"", json);
        Assert.Contains("\"idempotencyKey\":\"6f1c2a8e-0000-4000-8000-000000000001\"", json);
        Assert.Contains("@idempotent(key: $idempotencyKey)", ShopifyGraph.SetStockMutation);

        // since 2026-04 the field must be there: null is the explicit "don't check", never left out
        var unguarded = JsonSerializer.Serialize(ShopifyGraph.StockVariables(change with { ChangeFrom = null }));
        Assert.Contains("\"changeFromQuantity\":null", unguarded);
    }

    [Fact]
    public void The_stock_answer_says_set_stale_or_refused()
    {
        var set = ShopifyGraph.StockResult(Data("""
            { "inventorySetQuantities": { "inventoryAdjustmentGroup": { "changes": [ { "name": "available", "delta": 8 }, { "name": "on_hand", "delta": 8 } ] },
              "userErrors": [] } }
            """));
        Assert.Equal((StockSetOutcome.Set, "Stock set (+8)."), (set.Outcome, set.Message));

        var stale = ShopifyGraph.StockResult(Data("""
            { "inventorySetQuantities": { "inventoryAdjustmentGroup": null,
              "userErrors": [ { "code": "CHANGE_FROM_QUANTITY_STALE", "field": ["input"], "message": "The quantity has changed." } ] } }
            """));
        Assert.Equal(StockSetOutcome.Stale, stale.Outcome);
        Assert.Contains("changed in Shopify", stale.Message);

        var refused = ShopifyGraph.StockResult(Data("""
            { "inventorySetQuantities": { "inventoryAdjustmentGroup": null,
              "userErrors": [ { "code": "INVALID_INVENTORY_ITEM", "field": ["input"], "message": "The inventory item couldn't be found." } ] } }
            """));
        Assert.Equal((StockSetOutcome.Refused, "Shopify: The inventory item couldn't be found."), (refused.Outcome, refused.Message));
    }

    [Fact]
    public void A_token_answer_gives_the_token_and_its_lifetime()
    {
        var (token, lifetime) = ShopifyGraph.ReadToken("""{ "access_token": "shpat_test", "scope": "read_products,write_inventory", "expires_in": 86399 }""");
        Assert.Equal(("shpat_test", TimeSpan.FromSeconds(86399)), (token, lifetime));
        Assert.Throws<ShopifyAdminException>(() => ShopifyGraph.ReadToken("""{ "scope": "read_products" }"""));
    }

    [Theory]
    [InlineData("""{"error":"app_not_installed"}""", "isn't installed")]
    [InlineData("""{"error":"shop_not_permitted","error_description":"Client credentials cannot be performed on this shop."}""", "same Dev Dashboard organisation")]
    [InlineData("""{"error":"invalid_client"}""", "client id and secret")]
    [InlineData("<html>oops</html>", "(400)")]
    public void A_refused_token_request_says_what_to_fix(string body, string expected) =>
        Assert.Contains(expected, ShopifyGraph.TokenError(400, body));

    [Fact]
    public void GraphQL_errors_are_read_and_the_rate_limit_is_told_apart()
    {
        Assert.Equal(((string?)null, false), ShopifyGraph.Errors(Data("""{ "data": { "shop": {} } }""")));
        var (message, throttled) = ShopifyGraph.Errors(Data("""{ "errors": [ { "message": "Throttled", "extensions": { "code": "THROTTLED" } } ] }"""));
        Assert.True(throttled);
        Assert.Equal("Shopify: Throttled", message);
        var (denied, _) = ShopifyGraph.Errors(Data("""{ "errors": [ { "message": "Access denied for locations field." } ] }"""));
        Assert.Contains("read_locations", denied);
    }

    [Theory]
    [InlineData(null, 10, StockLevel.Untracked)]
    [InlineData(0, 10, StockLevel.Out)]
    [InlineData(-2, 10, StockLevel.Out)]
    [InlineData(10, 10, StockLevel.Low)]
    [InlineData(11, 10, StockLevel.Ok)]
    [InlineData(1, 0, StockLevel.Ok)]
    public void Stock_reads_against_the_low_stock_level(int? quantity, int lowAt, StockLevel expected) =>
        Assert.Equal(expected, CommerceRules.Stock(quantity, lowAt));

    [Fact]
    public void Order_lines_keep_what_is_left_and_stock_webhooks_are_read()
    {
        var order = ShopifyPayloads.Order(Data("""
            { "id": 7547531395239, "name": "#1001", "currency": "INR", "line_items": [
                { "id": 1, "title": "Selling Plans Ski Wax", "quantity": 1, "current_quantity": 0, "price": "24.95" },
                { "id": 2, "title": "The Hidden Snowboard", "quantity": 1, "current_quantity": 1, "price": "749.95" },
                { "id": 3, "title": "Older payload", "quantity": 2, "price": "1.00" } ] }
            """));
        Assert.Equal(new int?[] { 0, 1, null }, order.Lines.Select(l => l.CurrentQuantity));

        var level = ShopifyPayloads.InventoryLevel(Data("""
            { "inventory_item_id": 49000000000001, "location_id": 81234567890, "available": 7, "updated_at": "2026-12-20T13:45:00+05:30" }
            """));
        Assert.Equal((49000000000001L, (long?)81234567890L, (int?)7, (DateTime?)new DateTime(2026, 12, 20, 8, 15, 0, DateTimeKind.Utc)),
            (level.InventoryItemId, level.LocationId, level.Available, level.UpdatedAt));
        Assert.Throws<JsonException>(() => ShopifyPayloads.InventoryLevel(Data("""{ "location_id": 1, "available": 3 }""")));
        Assert.True(CommerceRules.Handles("inventory_levels/update"));
        Assert.Contains("inventory_levels/update", CommerceRules.SubscribeTo);
    }
}
