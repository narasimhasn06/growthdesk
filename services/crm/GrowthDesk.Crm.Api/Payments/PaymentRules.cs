using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GrowthDesk.Crm.Api.Payments;

/// Day 22: the parts of a Razorpay webhook GrowthDesk reads. Notes is the link's notes, copied by Razorpay onto its payments;
/// growthdesk_payment there is the PaymentRecord the link was made for.
public sealed record RzpPayment(string Id, long Amount, string Currency, string? Status, string? OrderId, string? Method, string? Email,
    string? Contact, string? Error, long AmountRefunded, DateTime? CreatedAt, IReadOnlyDictionary<string, string> Notes);
public sealed record RzpLink(string Id, string? ReferenceId, string? Status, long Amount, long AmountPaid, string? ShortUrl,
    IReadOnlyDictionary<string, string> Notes);
public sealed record RzpRefund(string Id, string PaymentId, long Amount, string Currency, string? Status, DateTime? CreatedAt,
    IReadOnlyDictionary<string, string> Notes);
public sealed record RzpEvent(string Event, DateTime? CreatedAt, RzpPayment? Payment, RzpLink? Link, RzpRefund? Refund);

/// Day 22: the rules of payments and access, kept apart from the database so they can be tested on their own.
public static class PaymentRules
{
    public const string Razorpay = "Razorpay";
    public const string Inr = "INR";
    public const string HookPrefix = "/api/hooks/razorpay";
    public const string SignatureHeader = "X-Razorpay-Signature";
    public const string EventIdHeader = "X-Razorpay-Event-Id";
    public const string NoteKey = "growthdesk_payment";

    public const long MinAmountMinor = 100;            // ₹1, Razorpay's smallest payment
    public const long MaxAmountMinor = 5_000_000;      // ₹50,000: a demo has no business taking more
    public const int MaxAccessDays = 3650;
    public const int LinkDays = 7;                     // how long a payment link stays open

    /// The Razorpay events GrowthDesk acts on. Others (order.paid, payment.authorized…) are logged and skipped.
    private static readonly HashSet<string> Topics =
        ["payment_link.paid", "payment.captured", "payment.failed", "refund.processed", "payment_link.cancelled", "payment_link.expired"];

    public static bool Handles(string topic) => Topics.Contains(topic);

    /// Keys: Razorpay:Accounts:{slug}:KeyId, :KeySecret (the API keys) and :WebhookSecret (set on the dashboard's webhook).
    public static string KeyIdKey(string slug) => $"Razorpay:Accounts:{slug}:KeyId";
    public static string KeySecretKey(string slug) => $"Razorpay:Accounts:{slug}:KeySecret";
    public static string WebhookSecretKey(string slug) => $"Razorpay:Accounts:{slug}:WebhookSecret";

    /// Razorpay signs the raw body: HMAC-SHA256 with the webhook secret, sent as lowercase hex.
    public static bool SignatureValid(string? header, byte[] body, string? secret)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrEmpty(secret)) return false;
        byte[] given;
        try { given = Convert.FromHexString(header.Trim()); }
        catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    public static string Sign(byte[] body, string secret) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();

    /// ₹1,499.00 from 149900 paise. Other currencies show their code: AED 49.00.
    public static string Money(long minor, string currency)
    {
        var amount = minor / 100m;
        return currency == Inr
            ? "₹" + amount.ToString("#,##0.00", CultureInfo.InvariantCulture)
            : $"{currency} {amount.ToString("#,##0.00", CultureInfo.InvariantCulture)}";
    }

    /// The problem with an offer as typed, or null. Amount in rupees, as people type it.
    public static (string Field, string Message)? CheckOffer(string? name, decimal? rupees, int? days)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length is < 2 or > 120) return ("name", "Name: 2 to 120 characters.");
        if (rupees is null || rupees * 100 < MinAmountMinor || rupees * 100 > MaxAmountMinor || decimal.Round(rupees.Value, 2) != rupees)
            return ("amount", $"Amount: {Money(MinAmountMinor, Inr)} to {Money(MaxAmountMinor, Inr)}, at most two decimals.");
        if (days is not null && days is < 1 or > MaxAccessDays) return ("accessDays", $"Access days: 1 to {MaxAccessDays}, or empty for no end.");
        return null;
    }

    public static DateTime? EndsAt(DateTime grantedAt, int? days) => days is null ? null : grantedAt.AddDays(days.Value);

    /// Active and not past its end. A grant past its end isn't revoked; it simply ran out.
    public static string GrantState(GrantStatus status, DateTime? endsAt, DateTime now) =>
        status == GrantStatus.Revoked ? "Revoked" : endsAt is { } end && end <= now ? "Ended" : "Active";

    /// The reference_id a link carries back to us: the PaymentRecord id without dashes (Razorpay allows 40 characters).
    public static string Reference(Guid id) => id.ToString("N");

    public static Guid? FromReference(string? reference) => Guid.TryParseExact(reference, "N", out var g) ? g : Guid.TryParse(reference, out g) ? g : null;

    /// Which of our payments a Razorpay event is about: the note we put on the link first, then the link's reference.
    public static Guid? OurPaymentId(RzpEvent e) =>
        Note(e.Payment?.Notes) ?? Note(e.Link?.Notes) ?? Note(e.Refund?.Notes) ?? FromReference(e.Link?.ReferenceId);

    private static Guid? Note(IReadOnlyDictionary<string, string>? notes) =>
        notes is not null && notes.TryGetValue(NoteKey, out var v) ? FromReference(v) : null;

    /// What a full or partial refund leaves.
    public static PaymentStatus AfterRefund(long amount, long refunded) => refunded >= amount ? PaymentStatus.Refunded : PaymentStatus.PartlyRefunded;

    // ---- the webhook body ----

    public static RzpEvent Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var name = Str(root, "event") ?? throw new JsonException("The event has no name.");
        var payload = root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
        return new RzpEvent(name, Time(root, "created_at"),
            Entity(payload, "payment") is { } pay ? Payment(pay) : null,
            Entity(payload, "payment_link") is { } link ? Link(link) : null,
            Entity(payload, "refund") is { } refund ? Refund(refund) : null);
    }

    /// The event's created_at, for ordering deliveries in the queue.
    public static DateTime? CreatedAt(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Time(doc.RootElement, "created_at");
        }
        catch (JsonException) { return null; }
    }

    public static string? EventName(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Str(doc.RootElement, "event");
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Entity(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var w) && w.ValueKind == JsonValueKind.Object
            && w.TryGetProperty("entity", out var e) && e.ValueKind == JsonValueKind.Object ? e : null;

    private static RzpPayment Payment(JsonElement e) => new(
        Str(e, "id") ?? throw new JsonException("The payment has no id."), Long(e, "amount"), Str(e, "currency") ?? Inr, Str(e, "status"),
        Str(e, "order_id"), Str(e, "method"), Str(e, "email"), Str(e, "contact"), Str(e, "error_description") ?? Str(e, "error_reason"),
        Long(e, "amount_refunded"), Time(e, "created_at"), Notes(e));

    private static RzpLink Link(JsonElement e) => new(
        Str(e, "id") ?? throw new JsonException("The payment link has no id."), Str(e, "reference_id"), Str(e, "status"), Long(e, "amount"),
        Long(e, "amount_paid"), Str(e, "short_url"), Notes(e));

    private static RzpRefund Refund(JsonElement e) => new(
        Str(e, "id") ?? throw new JsonException("The refund has no id."),
        Str(e, "payment_id") ?? throw new JsonException("The refund has no payment id."), Long(e, "amount"), Str(e, "currency") ?? Inr,
        Str(e, "status"), Time(e, "created_at"), Notes(e));

    /// Razorpay sends notes as an object, or as an empty array when there are none.
    private static IReadOnlyDictionary<string, string> Notes(JsonElement e)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (e.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.Object)
            foreach (var p in n.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number) notes[p.Name] = p.Value.ToString();
        return notes;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static DateTime? Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var s) && s > 0
            ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime : null;

    public static string Cut(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
