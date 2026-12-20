using System.Globalization;
using System.Text;

namespace GrowthDesk.Crm.Api.Commerce;

public sealed record RepCode(Guid RepId, string Code);
public sealed record Attribution(Guid RepId, string Via);
public sealed record ReorderStatus(DateOnly? LastOrder, int? EveryDays, bool Learned, DateOnly? DueOn, int? DaysLeft, string State);

/// Day 20: the rules for reps, commissions and reorders, kept free of the database so they are tested on their own.
public static class WholesaleRules
{
    public const decimal MaxPercent = 50m;
    public const int DueSoonDays = 3;
    public const int MaxMessage = 1000;

    /// A rep code as the store's discount code: upper case letters, digits, - and _, 3 to 30 characters. Null otherwise.
    public static string? CleanCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim().ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') sb.Append(ch);
            else return null;   // a space or a symbol would never match what the customer types at checkout
        }
        return sb.Length is >= 3 and <= 30 ? sb.ToString() : null;
    }

    /// 0 to 50 percent, at most two decimals.
    public static bool PercentValid(decimal? p) => p is { } v && v >= 0 && v <= MaxPercent && decimal.Round(v, 2) == v;

    /// The commission on an order's net (never below zero), rounded to the cent.
    public static decimal Amount(decimal basis, decimal percent) =>
        decimal.Round(Math.Max(0m, basis) * percent / 100m, 2, MidpointRounding.AwayFromZero);

    /// Who an order credits: a rep whose code the order used comes first (the first such code on the order); otherwise
    /// the rep who looks after the buyer's wholesale account; otherwise nobody.
    public static Attribution? Attribute(IEnumerable<string> orderCodes, IReadOnlyList<RepCode> activeReps, Guid? accountRepId)
    {
        foreach (var code in orderCodes)
        {
            var rep = activeReps.FirstOrDefault(r => string.Equals(r.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (rep is not null) return new Attribution(rep.RepId, $"code {rep.Code}");
        }
        return accountRepId is { } id && activeReps.Any(r => r.RepId == id) ? new Attribution(id, "account") : null;
    }

    /// The usual gap between orders: the median of the last five gaps between order days. Needs two order days or more.
    public static int? LearnInterval(IEnumerable<DateOnly> orderDays)
    {
        var days = orderDays.Distinct().Order().ToList();
        if (days.Count < 2) return null;
        var gaps = days.Zip(days.Skip(1), (a, b) => b.DayNumber - a.DayNumber).TakeLast(5).Order().ToList();
        var median = gaps.Count % 2 == 1 ? gaps[gaps.Count / 2] : (gaps[gaps.Count / 2 - 1] + gaps[gaps.Count / 2] + 1) / 2;
        return Math.Clamp(median, 1, 365);
    }

    /// Where an account stands: No orders, Learning (one order, no rhythm set), Ok, Due soon (3 days or less), Due today,
    /// Overdue.
    public static ReorderStatus Reorder(IReadOnlyCollection<DateOnly> orderDays, int? everyDays, DateOnly today)
    {
        if (orderDays.Count == 0) return new ReorderStatus(null, everyDays, false, null, null, "No orders");
        var last = orderDays.Max();
        var learned = everyDays is null;
        var every = everyDays ?? LearnInterval(orderDays);
        if (every is null) return new ReorderStatus(last, null, true, null, null, "Learning");
        var due = last.AddDays(every.Value);
        var left = due.DayNumber - today.DayNumber;
        var state = left > DueSoonDays ? "Ok" : left > 0 ? "Due soon" : left == 0 ? "Due today" : "Overdue";
        return new ReorderStatus(last, every, learned, due, left, state);
    }

    /// The team is told once per due date: when the account is due or overdue and hasn't been alerted since it fell due.
    public static bool NeedsAlert(ReorderStatus s, DateTime? lastAlertedAt) =>
        s.State is "Due today" or "Overdue" && s.DueOn is { } due
        && (lastAlertedAt is null || DateOnly.FromDateTime(lastAlertedAt.Value) < due);

    /// The store link that applies the rep's code: Shopify's /discount/CODE path, then the home page.
    public static string StoreLink(string shopDomain, string code) =>
        $"https://{shopDomain.Trim().TrimEnd('/')}/discount/{Uri.EscapeDataString(code)}?redirect=%2F";

    public const string DefaultReminder =
        "Hello {first_name}, it has been {days} days since {business}'s last order ({order}). Shall we send the usual? " +
        "Reply to this message and we'll get it ready.";

    public static string Render(string template, string firstName, string business, int days, string order) =>
        template
            .Replace("{first_name}", string.IsNullOrWhiteSpace(firstName) ? "there" : firstName.Trim(), StringComparison.Ordinal)
            .Replace("{business}", business, StringComparison.Ordinal)
            .Replace("{days}", days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{order}", order, StringComparison.Ordinal);
}
