using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 17: the rules of the Shopify webhook pipeline, kept free of the database so they are tested on their own.
public static partial class CommerceRules
{
    public const string Shopify = "Shopify";
    public const string HookPrefix = "/api/hooks/shopify";

    /// Day 23: sales, discount results and commissions count goods only: the order's subtotal (after discounts, before
    /// shipping and tax) less the goods refunded. Shipping is the courier's money, not something a rep or a code sold.
    public static decimal Goods(ShopOrder o) => Math.Max(0m, o.Subtotal - GoodsRefunded(o));

    public static decimal GoodsRefunded(ShopOrder o) => o.RefundedGoods ?? Math.Min(o.Refunded, o.Subtotal);

    /// Counts one refund on the order: all of it in Refunded, its goods part (or all of it, when the store didn't say) in
    /// RefundedGoods, never more goods than the order had.
    public static void AddRefund(ShopOrder o, decimal amount, decimal? goods)
    {
        var before = GoodsRefunded(o);
        o.Refunded += amount;
        o.RefundedGoods = Math.Min(o.Subtotal, before + Math.Max(0m, goods ?? amount));
    }

    public const string SignatureHeader = "X-Shopify-Hmac-Sha256";
    public const string TopicHeader = "X-Shopify-Topic";
    public const string ShopHeader = "X-Shopify-Shop-Domain";
    public const string DeliveryHeader = "X-Shopify-Webhook-Id";
    public const string EventHeader = "X-Shopify-Event-Id";
    public const string TriggeredHeader = "X-Shopify-Triggered-At";
    public const string TestHeader = "X-Shopify-Test";

    /// A delivery that fails this many times stops being retried and waits for a person (Dead).
    public const int MaxAttempts = 6;

    /// The topics GrowthDesk applies. Anything else is stored as Skipped, still answered 200, so Shopify keeps the
    /// subscription healthy (it removes an address that keeps failing).
    public static readonly string[] Topics =
    [
        "orders/create", "orders/updated", "orders/paid", "orders/cancelled", "orders/fulfilled", "orders/partially_fulfilled",
        "refunds/create", "products/create", "products/update", "products/delete", "customers/create", "customers/update",
        "inventory_levels/update",   // Day 18
    ];

    /// The topics to subscribe to in the Shopify admin (the others arrive as part of these).
    public static readonly string[] SubscribeTo =
        ["orders/create", "orders/updated", "refunds/create", "products/create", "products/update", "products/delete", "customers/create", "customers/update",
         "inventory_levels/update"];

    public static bool Handles(string topic) => Topics.Contains(topic);

    /// The configuration key that holds a workspace's store signing secret: Shopify:Stores:{slug}:WebhookSecret.
    public static string SecretKey(string slug) => $"Shopify:Stores:{slug}:WebhookSecret";
    public static string DomainKey(string slug) => $"Shopify:Stores:{slug}:Domain";

    /// Day 18: the Admin API. A Dev Dashboard app's client id and secret (exchanged for a 24-hour token), or a fixed
    /// token from an older admin-made app. Configuration only, never the database.
    public static string ClientIdKey(string slug) => $"Shopify:Stores:{slug}:ClientId";
    public static string ClientSecretKey(string slug) => $"Shopify:Stores:{slug}:ClientSecret";
    public static string AdminTokenKey(string slug) => $"Shopify:Stores:{slug}:AdminToken";

    /// Day 18: how a variant's stock reads against the workspace's low-stock level.
    public static StockLevel Stock(int? quantity, int lowAt) => quantity switch
    {
        null => StockLevel.Untracked,
        <= 0 => StockLevel.Out,
        var q when q <= lowAt => StockLevel.Low,
        _ => StockLevel.Ok,
    };

    /// Day 18: a stock level to set from GrowthDesk: a whole number, 0 to 1,000,000.
    public const int MaxStock = 1_000_000;
    public static bool StockValid(int? quantity) => quantity is >= 0 and <= MaxStock;

    /// Shopify signs the raw body with HMAC-SHA256 and the store's (or app's) secret, base64-encoded.
    /// Compared in constant time; no secret, no header or a malformed header is never valid.
    public static bool SignatureValid(string? header, byte[] body, string? secret)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrEmpty(secret)) return false;
        byte[] given;
        try { given = Convert.FromBase64String(header.Trim()); }
        catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    public static string Sign(byte[] body, string secret) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    /// How long to wait before trying a failed delivery again: 1 min, 5 min, 15 min, 1 h, 4 h.
    public static TimeSpan Backoff(int attempts) => attempts switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        3 => TimeSpan.FromMinutes(15),
        4 => TimeSpan.FromHours(1),
        _ => TimeSpan.FromHours(4),
    };

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,60}\\.myshopify\\.com$")]
    private static partial Regex ShopDomainPattern();

    public static bool IsShopDomain(string? domain) => domain is not null && ShopDomainPattern().IsMatch(domain);

    /// "https://Northpaw-Treats-Demo.myshopify.com/admin" → "northpaw-treats-demo.myshopify.com"; null when it isn't one.
    public static string? CleanShopDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var d = raw.Trim().ToLowerInvariant();
        if (d.StartsWith("https://", StringComparison.Ordinal)) d = d[8..];
        else if (d.StartsWith("http://", StringComparison.Ordinal)) d = d[7..];
        var slash = d.IndexOf('/');
        if (slash >= 0) d = d[..slash];
        return IsShopDomain(d) ? d : null;
    }

    /// A late update must not undo a newer one: true when both times are known and the incoming one is earlier.
    public static bool IsOlder(DateTime? incoming, DateTime? held) => incoming is { } i && held is { } h && i < h;

    /// The resource id at the top of a payload ("id"), for the webhook log. Null when it has none.
    public static string? ResourceId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var id)
                ? id.ValueKind switch { JsonValueKind.Number => id.GetRawText(), JsonValueKind.String => id.GetString(), _ => null }
                : null;
        }
        catch (JsonException) { return null; }
    }

    public static DateTime? ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : null;

    public static string Cut(string? text, int max) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= max ? text : text[..(max - 1)] + "…";
}

public enum StockLevel { Untracked, Out, Low, Ok }

/// Thrown by a step that can't be applied yet but will be later (a refund before its order): the delivery is retried.
public sealed class CommerceNotReadyException(string message) : Exception(message);
