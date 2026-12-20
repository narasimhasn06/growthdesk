using System.Globalization;
using System.Text;

namespace GrowthDesk.Crm.Api.Commerce;

public sealed record LotStock(Guid LotId, int Remaining, DateOnly? BestBefore, DateOnly ReceivedOn);
public sealed record HeldUnits(Guid AllocationId, int Quantity, DateTime At);

/// Day 19: the rules for lots, kept free of the database so they are tested on their own.
public static class LotRules
{
    public const int MaxQuantity = 1_000_000;
    public const int MaxMessage = 1000;

    /// First expiry, first out: lots with the earliest best-before date first (a lot without one goes last), then the
    /// oldest received. A lot past its best-before date on the order's day, or with nothing left, is never used. Returns
    /// what to take from each lot; the total can be less than asked when the lots run out.
    public static List<(Guid LotId, int Quantity)> Plan(IEnumerable<LotStock> lots, int need, DateOnly on)
    {
        var plan = new List<(Guid, int)>();
        if (need <= 0) return plan;
        foreach (var lot in lots
                     .Where(l => l.Remaining > 0 && (l.BestBefore is null || l.BestBefore >= on))
                     .OrderBy(l => l.BestBefore ?? DateOnly.MaxValue).ThenBy(l => l.ReceivedOn).ThenBy(l => l.LotId))
        {
            var take = Math.Min(need, lot.Remaining);
            plan.Add((lot.LotId, take));
            need -= take;
            if (need == 0) break;
        }
        return plan;
    }

    /// Units to give back (a refund, an edit, a cancellation): the newest allocations first, so the earliest-expiring
    /// lot keeps what it sent. Returns each allocation's new quantity (0 = remove it).
    public static List<(Guid AllocationId, int Quantity)> Trim(IEnumerable<HeldUnits> held, int excess)
    {
        var changes = new List<(Guid, int)>();
        foreach (var h in held.OrderByDescending(h => h.At).ThenByDescending(h => h.AllocationId))
        {
            if (excess <= 0) break;
            var give = Math.Min(excess, h.Quantity);
            changes.Add((h.AllocationId, h.Quantity - give));
            excess -= give;
        }
        return changes;
    }

    /// A lot number typed by a person: upper case, letters, digits and - _ . / only, at most 40 characters. Null when
    /// nothing usable is left.
    public static string? CleanCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim().ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or '/') sb.Append(ch);
            else if (char.IsWhiteSpace(ch)) sb.Append('-');
        }
        var code = sb.ToString().Trim('-');
        if (code.Length > 40) code = code[..40];
        return code.Length > 0 ? code : null;
    }

    /// The lot number GrowthDesk gives when none is typed: the SKU and the day received (NP-SAL-200-261220), with -2,
    /// -3... when that is taken.
    public static string DefaultCode(string? sku, DateOnly receivedOn, Func<string, bool> taken)
    {
        var stem = CleanCode(sku) ?? "LOT";
        if (stem.Length > 30) stem = stem[..30];
        var code = $"{stem}-{receivedOn.ToString("yyMMdd", CultureInfo.InvariantCulture)}";
        if (!taken(code)) return code;
        for (var n = 2; n < 1000; n++)
            if (!taken($"{code}-{n}")) return $"{code}-{n}";
        return $"{code}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
    }

    /// What is wrong with a lot to receive, or null.
    public static string? Problem(int? quantity, DateOnly? receivedOn, DateOnly? bestBefore, DateOnly today)
    {
        if (quantity is not (>= 1 and <= MaxQuantity)) return $"Quantity: a whole number from 1 to {MaxQuantity:N0}.";
        if (receivedOn is null) return "Received: the day the lot arrived.";
        if (receivedOn > today.AddDays(1)) return "Received: that day hasn't come yet.";
        if (receivedOn < today.AddYears(-5)) return "Received: more than five years ago.";
        if (bestBefore is { } bb && bb < receivedOn) return "Best before: earlier than the day it arrived.";
        return null;
    }

    /// How a lot reads today: Recalled, Expired (past best before), Used up (nothing left) or Active.
    public static string State(LotStatus status, int remaining, DateOnly? bestBefore, DateOnly today) =>
        status == LotStatus.Recalled ? "Recalled"
        : bestBefore is { } bb && bb < today ? "Expired"
        : remaining <= 0 ? "Used up"
        : "Active";

    public const string DefaultSubject = "Important: recall of {product}";

    public const string DefaultMessage =
        "Hello {first_name}, we are recalling {product}, lot {lot}, which was in your order {order}. " +
        "Please stop using it and reply to this message: we will refund or replace it. We're sorry for the trouble.";

    /// Fills {first_name}, {product}, {lot}, {order} and {best_before}; anything else in braces stays as typed.
    public static string Render(string template, string firstName, string product, string lot, string order, DateOnly? bestBefore) =>
        template
            .Replace("{first_name}", string.IsNullOrWhiteSpace(firstName) ? "there" : firstName.Trim(), StringComparison.Ordinal)
            .Replace("{product}", product, StringComparison.Ordinal)
            .Replace("{lot}", lot, StringComparison.Ordinal)
            .Replace("{order}", order, StringComparison.Ordinal)
            .Replace("{best_before}", bestBefore?.ToString("d MMM yyyy", CultureInfo.InvariantCulture) ?? "no date", StringComparison.Ordinal);
}
