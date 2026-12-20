using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GrowthDesk.Crm.Api.Commerce;

public sealed record ShopLocation(long Id, string Name, bool Active);
/// PrimaryLocationId: the store's primary location, where GrowthDesk follows and sets stock.
public sealed record ShopInfo(string Name, string Currency, string? Domain, IReadOnlyList<ShopLocation> Locations, long? PrimaryLocationId = null);
public sealed record ProductPage(IReadOnlyList<ShopifyProduct> Products, string? NextCursor);

/// Day 18: one stock level to set in the store. ChangeFrom is the level GrowthDesk last saw: Shopify sets the new level only
/// if the store still has that one (null = set it whatever the store has). The idempotency key makes a repeated request
/// (a double click, a retry after a timeout) change the stock once.
public sealed record StockChange(long InventoryItemId, long LocationId, int Quantity, int? ChangeFrom, string IdempotencyKey, string Reference);

public enum StockSetOutcome { Set, Stale, Refused }
public sealed record StockSetResult(StockSetOutcome Outcome, string Message);

/// Day 21: a percentage-off code for one product, from StartsAt to EndsAt, for every customer.
public sealed record DiscountRequest(string Code, string Title, int Percent, long ProductId, DateTime StartsAt, DateTime EndsAt);
/// Day 21: Created with the discount's id, or not, with Shopify's reason (a code already taken, a missing scope).
public sealed record DiscountResult(bool Created, string? DiscountId, string Message);

/// Day 18: Shopify said no (no credentials, a refused token, an error), in words a person can act on.
public sealed class ShopifyAdminException(string message) : Exception(message);

/// Day 18: the parts of the Shopify Admin API (GraphQL) that GrowthDesk uses. The tests replace it with a fake.
public interface IShopifyAdmin
{
    /// True when the workspace's store has Admin API credentials in configuration.
    bool Configured(string slug);
    Task<ShopInfo> ShopAsync(string slug, string shop, CancellationToken ct);
    Task<ProductPage> ProductsAsync(string slug, string shop, string? after, CancellationToken ct);
    Task<StockSetResult> SetStockAsync(string slug, string shop, StockChange change, CancellationToken ct);
    /// Day 21: needs the write_discounts scope.
    Task<DiscountResult> CreateDiscountAsync(string slug, string shop, DiscountRequest request, CancellationToken ct);
}

/// Day 18: the GraphQL documents and the readers for their answers, kept apart from HTTP so they are tested on their own.
public static class ShopifyGraph
{
    public const string ApiVersion = "2026-10";

    public const string ShopQuery = """
        query GrowthDeskShop {
          shop { name currencyCode myshopifyDomain }
          primary: location { legacyResourceId }
          locations(first: 20) { nodes { legacyResourceId name isActive } }
        }
        """;

    public const string ProductsQuery = """
        query GrowthDeskProducts($after: String) {
          products(first: 50, after: $after, sortKey: ID) {
            pageInfo { hasNextPage endCursor }
            nodes {
              legacyResourceId title handle vendor productType status tags updatedAt
              variants(first: 100) {
                nodes { legacyResourceId title sku price inventoryQuantity inventoryItem { legacyResourceId tracked } }
              }
            }
          }
        }
        """;

    // As of 2026-04 every quantity needs changeFromQuantity (null opts out of the check) and the mutation needs
    // @idempotent, so a repeated request changes the stock once.
    public const string SetStockMutation = """
        mutation GrowthDeskSetStock($input: InventorySetQuantitiesInput!, $idempotencyKey: String!) {
          inventorySetQuantities(input: $input) @idempotent(key: $idempotencyKey) {
            inventoryAdjustmentGroup { changes { name delta } }
            userErrors { code field message }
          }
        }
        """;

    // Day 21: an "amount off products" code: a percentage off one product, for every customer, between two times.
    public const string DiscountMutation = """
        mutation GrowthDeskDiscount($basicCodeDiscount: DiscountCodeBasicInput!) {
          discountCodeBasicCreate(basicCodeDiscount: $basicCodeDiscount) {
            codeDiscountNode { id }
            userErrors { code field message }
          }
        }
        """;

    public static object DiscountVariables(DiscountRequest r) => new Dictionary<string, object?>
    {
        ["basicCodeDiscount"] = new Dictionary<string, object?>
        {
            ["title"] = r.Title,
            ["code"] = r.Code,
            ["startsAt"] = r.StartsAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["endsAt"] = r.EndsAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["context"] = new Dictionary<string, object?> { ["all"] = "ALL" },
            ["customerGets"] = new Dictionary<string, object?>
            {
                ["value"] = new Dictionary<string, object?> { ["percentage"] = Math.Round(r.Percent / 100m, 4) },
                ["items"] = new Dictionary<string, object?>
                {
                    ["products"] = new Dictionary<string, object?> { ["productsToAdd"] = new[] { Gid("Product", r.ProductId) } },
                },
            },
            ["appliesOncePerCustomer"] = false,
        },
    };

    public static DiscountResult DiscountResultOf(JsonElement data)
    {
        var result = data.GetProperty("discountCodeBasicCreate");
        var errors = result.TryGetProperty("userErrors", out var u) && u.ValueKind == JsonValueKind.Array ? u.EnumerateArray().ToList() : [];
        if (errors.Count > 0)
            return new DiscountResult(false, null, "Shopify: " + string.Join(" ", errors.Select(e => Str(e, "message")).OfType<string>().Take(3)));
        var id = result.TryGetProperty("codeDiscountNode", out var n) && n.ValueKind == JsonValueKind.Object ? Str(n, "id") : null;
        return id is null
            ? new DiscountResult(false, null, "Shopify's answer had no discount id.")
            : new DiscountResult(true, id, "Discount code created in Shopify.");
    }

    public static string Gid(string type, long id) => $"gid://shopify/{type}/{id.ToString(CultureInfo.InvariantCulture)}";

    public static object StockVariables(StockChange c) => new Dictionary<string, object?>
    {
        ["input"] = new Dictionary<string, object?>
        {
            ["name"] = "available",
            ["reason"] = "correction",
            ["referenceDocumentUri"] = c.Reference,
            ["quantities"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["inventoryItemId"] = Gid("InventoryItem", c.InventoryItemId),
                    ["locationId"] = Gid("Location", c.LocationId),
                    ["quantity"] = c.Quantity,
                    ["changeFromQuantity"] = c.ChangeFrom,   // written as null when unknown: that is the opt-out, not an omission
                },
            },
        },
        ["idempotencyKey"] = c.IdempotencyKey,
    };

    /// The token endpoint's answer: { "access_token": "...", "scope": "...", "expires_in": 86399 }.
    public static (string Token, TimeSpan Lifetime) ReadToken(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var token = Str(root, "access_token");
        if (string.IsNullOrEmpty(token)) throw new ShopifyAdminException("Shopify's token answer had no access_token.");
        var seconds = root.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) && s > 0 ? s : 86_399;
        return (token, TimeSpan.FromSeconds(seconds));
    }

    /// The token endpoint said no: what it means for the person setting it up.
    public static string TokenError(int status, string body)
    {
        string? code = null, description = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            code = Str(doc.RootElement, "error");
            description = Str(doc.RootElement, "error_description");
        }
        catch (JsonException) { /* not JSON: use the status */ }
        return code switch
        {
            "app_not_installed" => "The GrowthDesk app isn't installed on this store: install it from the Dev Dashboard.",
            "shop_not_permitted" => "Shopify won't give this app a token for this store: the store must be in the same Dev Dashboard organisation as the app.",
            "invalid_client" => "Shopify didn't accept the client id and secret: copy them again from the app's settings in the Dev Dashboard.",
            not null => $"Shopify refused the token request ({code}{(description is null ? "" : $": {description}")}).",
            null => $"Shopify refused the token request ({status}).",
        };
    }

    /// Top-level GraphQL errors: the message to show, and whether it was only the rate limit (try again shortly).
    public static (string? Message, bool Throttled) Errors(JsonElement root)
    {
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() == 0)
            return (null, false);
        var throttled = errors.EnumerateArray().Any(e =>
            e.TryGetProperty("extensions", out var x) && x.ValueKind == JsonValueKind.Object && Str(x, "code") == "THROTTLED");
        var messages = errors.EnumerateArray().Select(e => Str(e, "message")).OfType<string>().Take(3);
        var text = string.Join(" ", messages);
        if (text.Contains("access denied", StringComparison.OrdinalIgnoreCase) || text.Contains("required access", StringComparison.OrdinalIgnoreCase))
            text += " Check the app's scopes in the Dev Dashboard (read_products, read_inventory, write_inventory, read_locations, write_discounts), release the version and approve it on the store.";
        return ($"Shopify: {(text.Length > 0 ? text : "the query failed.")}", throttled);
    }

    /// Whether an Errors() message is Shopify saying the token lacks a scope.
    public static bool AccessDenied(string message) =>
        message.Contains("access denied", StringComparison.OrdinalIgnoreCase) || message.Contains("required access", StringComparison.OrdinalIgnoreCase);

    public static ShopInfo Shop(JsonElement data)
    {
        var shop = data.GetProperty("shop");
        var locations = Nodes(data, "locations").Select(l => new ShopLocation(
            LongId(l), Str(l, "name") ?? "Location", !l.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False)).ToList();
        long? primary = data.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.Object && LongId(p) is var id && id != 0 ? id : null;
        return new ShopInfo(Str(shop, "name") ?? "", (Str(shop, "currencyCode") ?? "").ToUpperInvariant(), Str(shop, "myshopifyDomain"), locations,
            primary);
    }

    public static ProductPage Products(JsonElement data)
    {
        var products = data.GetProperty("products");
        var list = Nodes(data, "products").Select(p =>
        {
            var variants = Nodes(p, "variants").Select(v =>
            {
                long? item = null;
                var tracked = true;
                if (v.TryGetProperty("inventoryItem", out var ii) && ii.ValueKind == JsonValueKind.Object)
                {
                    item = ParseLong(Str(ii, "legacyResourceId"));
                    tracked = !(ii.TryGetProperty("tracked", out var t) && t.ValueKind == JsonValueKind.False);
                }
                int? stock = tracked && v.TryGetProperty("inventoryQuantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetInt32() : null;
                return new ShopifyVariant(LongId(v), Str(v, "title") ?? "Default", Str(v, "sku") is { Length: > 0 } sku ? sku : null,
                    decimal.TryParse(Str(v, "price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price) ? price : 0m, stock, item);
            }).Where(v => v.Id != 0).ToList();
            var tags = p.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Select(x => x.GetString()?.Trim() ?? "").Where(x => x.Length is > 0 and <= 40)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList()
                : [];
            return new ShopifyProduct(LongId(p), Str(p, "title") ?? "Untitled product", Str(p, "handle"), Str(p, "vendor") is { Length: > 0 } vendor ? vendor : null,
                Str(p, "productType") is { Length: > 0 } type ? type : null, (Str(p, "status") ?? "active").ToLowerInvariant(), tags,
                CommerceRules.ParseTime(Str(p, "updatedAt")), variants);
        }).Where(p => p.Id != 0).ToList();
        string? next = null;
        if (products.TryGetProperty("pageInfo", out var info) && info.TryGetProperty("hasNextPage", out var more) && more.ValueKind == JsonValueKind.True)
            next = Str(info, "endCursor");
        return new ProductPage(list, next);
    }

    public static StockSetResult StockResult(JsonElement data)
    {
        var result = data.GetProperty("inventorySetQuantities");
        var errors = result.TryGetProperty("userErrors", out var u) && u.ValueKind == JsonValueKind.Array ? u.EnumerateArray().ToList() : [];
        if (errors.Any(e => Str(e, "code") == "CHANGE_FROM_QUANTITY_STALE"))
            return new StockSetResult(StockSetOutcome.Stale,
                "The stock changed in Shopify since GrowthDesk last saw it, so nothing was changed. Press Sync and try again.");
        if (errors.Count > 0)
            return new StockSetResult(StockSetOutcome.Refused,
                "Shopify: " + string.Join(" ", errors.Select(e => Str(e, "message")).OfType<string>().Take(3)));
        int? delta = null;
        if (result.TryGetProperty("inventoryAdjustmentGroup", out var g) && g.ValueKind == JsonValueKind.Object)
            delta = Nodes(g, "changes", flat: true).Where(c => Str(c, "name") == "available")
                .Select(c => c.TryGetProperty("delta", out var d) && d.TryGetInt32(out var n) ? n : 0).FirstOrDefault();
        return new StockSetResult(StockSetOutcome.Set, delta is null or 0 ? "Stock set; it was already that." : $"Stock set ({delta:+0;-0}).");
    }

    // ---- readers ----

    /// { "name": { "nodes": [...] } }, or { "name": [...] } with flat.
    private static IEnumerable<JsonElement> Nodes(JsonElement e, string name, bool flat = false)
    {
        if (!e.TryGetProperty(name, out var c)) return [];
        if (flat) return c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().ToList() : [];
        return c.ValueKind == JsonValueKind.Object && c.TryGetProperty("nodes", out var n) && n.ValueKind == JsonValueKind.Array
            ? n.EnumerateArray().ToList()
            : [];
    }

    private static long LongId(JsonElement e) => ParseLong(Str(e, "legacyResourceId")) ?? 0;

    private static long? ParseLong(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;
}

/// Day 18: the Admin API over HTTP. A Dev Dashboard app's client id and secret are exchanged for a token (client
/// credentials grant, 24 hours), kept in memory and renewed 5 minutes before it ends or when Shopify refuses it. The
/// store address comes from the workspace (a checked myshopify.com domain), never from a request.
public sealed class ShopifyAdminClient(IHttpClientFactory http, IConfiguration config, TimeProvider clock, ILogger<ShopifyAdminClient> log)
    : IShopifyAdmin
{
    public const string HttpClientName = "shopify-admin";
    private readonly ConcurrentDictionary<string, (string Token, DateTime Expires)> _tokens = new();

    public bool Configured(string slug) =>
        !string.IsNullOrWhiteSpace(config[CommerceRules.AdminTokenKey(slug)])
        || (!string.IsNullOrWhiteSpace(config[CommerceRules.ClientIdKey(slug)]) && !string.IsNullOrWhiteSpace(config[CommerceRules.ClientSecretKey(slug)]));

    public async Task<ShopInfo> ShopAsync(string slug, string shop, CancellationToken ct) =>
        ShopifyGraph.Shop(await GraphAsync(slug, shop, ShopifyGraph.ShopQuery, null, ct));

    public async Task<ProductPage> ProductsAsync(string slug, string shop, string? after, CancellationToken ct) =>
        ShopifyGraph.Products(await GraphAsync(slug, shop, ShopifyGraph.ProductsQuery, new Dictionary<string, object?> { ["after"] = after }, ct));

    public async Task<StockSetResult> SetStockAsync(string slug, string shop, StockChange change, CancellationToken ct) =>
        ShopifyGraph.StockResult(await GraphAsync(slug, shop, ShopifyGraph.SetStockMutation, ShopifyGraph.StockVariables(change), ct));

    public async Task<DiscountResult> CreateDiscountAsync(string slug, string shop, DiscountRequest request, CancellationToken ct) =>
        ShopifyGraph.DiscountResultOf(await GraphAsync(slug, shop, ShopifyGraph.DiscountMutation, ShopifyGraph.DiscountVariables(request), ct));

    private async Task<JsonElement> GraphAsync(string slug, string shop, string query, object? variables, CancellationToken ct)
    {
        if (!CommerceRules.IsShopDomain(shop)) throw new ShopifyAdminException("The workspace's store address isn't a myshopify.com address.");
        var renewed = false;
        for (var attempt = 1; ; attempt++)
        {
            var token = await TokenAsync(slug, shop, ct);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{shop}/admin/api/{ShopifyGraph.ApiVersion}/graphql.json")
            {
                Content = JsonContent.Create(new { query, variables }),
            };
            req.Headers.Add("X-Shopify-Access-Token", token);
            using var res = await SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);

            if (res.StatusCode == HttpStatusCode.Unauthorized && !renewed && !FixedToken(slug))
            {
                _tokens.TryRemove(shop, out _);   // revoked or ended early: get a new one once
                renewed = true;
                continue;
            }
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
                continue;
            }
            if (!res.IsSuccessStatusCode)
                throw new ShopifyAdminException(res.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Shopify refused the Admin API token. Check the app is installed on the store and the credentials are current.",
                    HttpStatusCode.Forbidden => "Shopify said the app may not do this. Check its scopes in the Dev Dashboard.",
                    HttpStatusCode.PaymentRequired => "The store is frozen or its plan has ended, so Shopify refused the call.",
                    HttpStatusCode.NotFound => "Shopify doesn't know this store address.",
                    _ => $"Shopify answered {(int)res.StatusCode}.",
                });

            using var doc = JsonDocument.Parse(text);
            var (error, throttled) = ShopifyGraph.Errors(doc.RootElement);
            if (throttled && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
                continue;
            }
            if (error is not null && ShopifyGraph.AccessDenied(error) && !renewed && !FixedToken(slug))
            {
                _tokens.TryRemove(shop, out _);   // a token from before the store approved a new scope: get a new one once
                renewed = true;
                continue;
            }
            if (error is not null) throw new ShopifyAdminException(error);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                throw new ShopifyAdminException("Shopify's answer had no data.");
            return data.Clone();
        }
    }

    private bool FixedToken(string slug) => !string.IsNullOrWhiteSpace(config[CommerceRules.AdminTokenKey(slug)]);

    private async Task<string> TokenAsync(string slug, string shop, CancellationToken ct)
    {
        var fixedToken = config[CommerceRules.AdminTokenKey(slug)];
        if (!string.IsNullOrWhiteSpace(fixedToken)) return fixedToken.Trim();

        var now = clock.GetUtcNow().UtcDateTime;
        if (_tokens.TryGetValue(shop, out var held) && held.Expires > now.AddMinutes(5)) return held.Token;

        var id = config[CommerceRules.ClientIdKey(slug)];
        var secret = config[CommerceRules.ClientSecretKey(slug)];
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret))
            throw new ShopifyAdminException("No Admin API credentials for this store: set the app's client id and secret.");

        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{shop}/admin/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = id.Trim(), ["client_secret"] = secret.Trim(),
            }),
        };
        using var res = await SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var message = ShopifyGraph.TokenError((int)res.StatusCode, body);
            log.LogWarning("Shopify token request for {Shop} refused: {Reason}", shop, message);
            throw new ShopifyAdminException(message);
        }
        var (token, lifetime) = ShopifyGraph.ReadToken(body);
        _tokens[shop] = (token, now + lifetime);
        log.LogInformation("Shopify Admin API token for {Shop} renewed, valid for {Hours:0} hours", shop, lifetime.TotalHours);
        return token;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        try { return await http.CreateClient(HttpClientName).SendAsync(req, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ShopifyAdminException("Shopify couldn't be reached. Try again in a minute.");
        }
    }
}
