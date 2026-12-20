using System.Globalization;
using System.Text;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 21: what GrowthDesk knows about one product when it looks for a discount. Stock: the store's total across its variants.
/// Sold30 / SoldPrev30: units sold in the last 30 days and the 30 before. ExpiringUnits: units left in active lots whose
/// best-before date falls within DiscountRules.ExpiryWindowDays; BestBefore: the soonest of those dates.
public sealed record ProductSignal(Guid ProductId, long ExternalId, string Title, decimal Price, int Stock, int Sold30, int SoldPrev30,
    int ExpiringUnits, DateOnly? BestBefore);

/// Day 21: what the rules suggest for a product: the kind, the percentage, how many days it runs (and the most it may run), and
/// the reason for the team in plain words.
public sealed record DiscountCandidate(SuggestionKind Kind, int Percent, int Days, int MaxDays, string Reason);

/// Day 21: the rules behind discount suggestions, kept apart from the database so they are tested on their own.
public static class DiscountRules
{
    public const int ExpiryWindowDays = 30;     // lots expiring within this many days are looked at
    public const int MinExpiringUnits = 5;      // fewer left over than this isn't worth a code
    public const int OverstockDays = 90;        // more stock than this many days of sales is overstock
    public const int OverstockMinUnits = 30;
    public const int SlowingMinPrevious = 10;   // "sales halved" needs at least this many sold in the 30 days before
    public const int RestDays = 14;             // a product whose suggestion was rejected isn't suggested again for this long
    public const int MinPercent = 5;
    public const int DefaultMaxPercent = 30;
    public const int AiBand = 5;                // the AI may move the rules' percentage by at most this many points
    public const int MaxPerRun = 5;             // the most new suggestions one run makes (so one run's AI cost stays small)

    /// The one suggestion for a product, if any: Expiring first, then Overstock, then Slowing. A product low on stock is never
    /// discounted for overstock or slowing sales; stock about to expire still is, as it is lost otherwise.
    public static DiscountCandidate? Suggest(ProductSignal s, DateOnly today, int lowStockAt, int maxPercent)
    {
        maxPercent = Math.Clamp(maxPercent, MinPercent, 90);
        var daily = s.Sold30 / 30m;

        if (s.ExpiringUnits >= MinExpiringUnits && s.BestBefore is { } bb)
        {
            var daysLeft = bb.DayNumber - today.DayNumber;
            if (daysLeft >= 4)
            {
                var willSell = (int)Math.Floor(daily * daysLeft);
                var leftOver = s.ExpiringUnits - willSell;
                if (leftOver >= MinExpiringUnits)
                {
                    var share = (decimal)leftOver / s.ExpiringUnits;
                    var pct = share >= 0.6m ? 25 : share >= 0.3m ? 20 : 15;
                    var maxDays = Math.Min(daysLeft - 2, 14);
                    return new DiscountCandidate(SuggestionKind.Expiring, Clamp(pct, maxPercent), maxDays, maxDays,
                        $"{s.ExpiringUnits} {Units(s.ExpiringUnits)} {Verb(s.ExpiringUnits)} best before {bb.ToString("d MMM", CultureInfo.InvariantCulture)} " +
                        $"({daysLeft} days). At {Pace(daily)} about {willSell} will sell by then, leaving {leftOver}.");
                }
            }
        }

        if (s.Stock <= lowStockAt) return null;

        var cover = daily > 0 ? s.Stock / daily : decimal.MaxValue;
        if (s.Stock >= OverstockMinUnits && cover >= OverstockDays)
        {
            var pct = cover >= 180 ? 15 : 10;
            return new DiscountCandidate(SuggestionKind.Overstock, Clamp(pct, maxPercent), 14, 30,
                s.Sold30 == 0
                    ? $"{s.Stock} in stock and none sold in the last 30 days."
                    : $"{s.Stock} in stock and {s.Sold30} sold in the last 30 days: about {Math.Round(cover):0} days of stock at that pace.");
        }

        if (s.SoldPrev30 >= SlowingMinPrevious && s.Sold30 * 2 <= s.SoldPrev30 && s.Stock > lowStockAt * 2)
            return new DiscountCandidate(SuggestionKind.Slowing, Clamp(10, maxPercent), 7, 30,
                $"{s.Sold30} sold in the last 30 days, down from {s.SoldPrev30} the 30 days before, with {s.Stock} in stock.");

        return null;
    }

    /// The percentage the AI may choose: within AiBand points of the rules' figure, and never above the maximum.
    public static (int Low, int High) Band(int rulePercent, int maxPercent) =>
        (Math.Max(MinPercent, rulePercent - AiBand), Math.Min(Math.Clamp(maxPercent, MinPercent, 90), rulePercent + AiBand));

    /// A code for the store: CLEAR-SALMON, SAVE-PEANUT, TREAT-CHICKEN: the kind, then the first word of the title, letters only,
    /// at most 8. No percentage in it, so it still reads right when the AI or a manager changes the figure.
    public static string Code(SuggestionKind kind, string title)
    {
        var prefix = kind switch { SuggestionKind.Expiring => "CLEAR", SuggestionKind.Overstock => "SAVE", _ => "TREAT" };
        // the first word that says something: "The Minimal Snowboard" gives MINIMAL, not THE
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in title.Trim().ToUpperInvariant() + " ")
        {
            if (c is >= 'A' and <= 'Z') { word.Append(c); continue; }
            if (word.Length > 0) words.Add(word.ToString());
            word.Clear();
        }
        var pick = words.FirstOrDefault(w => !CodeStopWords.Contains(w)) ?? words.FirstOrDefault();
        return pick is null ? $"{prefix}-NOW" : $"{prefix}-{pick[..Math.Min(pick.Length, 8)]}";
    }

    private static readonly HashSet<string> CodeStopWords = ["THE", "A", "AN", "OF", "AND", "FOR", "WITH", "MY", "OUR", "NEW"];

    /// The code itself, or with -2, -3... when it is taken (by another suggestion or a rep).
    public static string UniqueCode(string code, ISet<string> taken)
    {
        if (!taken.Contains(code)) return code;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{code}-{n}")) return $"{code}-{n}";
    }

    /// A manager's own code: A-Z, 0-9, - and _, 3 to 30 characters, upper case. Null when it isn't one.
    public static string? CleanCode(string? code) => WholesaleRules.CleanCode(code);

    /// The line for customers, without AI.
    public static string Pitch(SuggestionKind kind, string title, int percent, string code) => kind switch
    {
        SuggestionKind.Expiring => $"{percent}% off {title} while this batch lasts: use code {code} at checkout.",
        SuggestionKind.Overstock => $"Stock up: {percent}% off {title} with code {code}.",
        _ => $"A little treat: {percent}% off {title} this week with code {code}.",
    };

    /// The title for the discount in Shopify's admin.
    public static string ShopTitle(SuggestionKind kind, string title, int percent) =>
        CommerceRules.Cut($"GrowthDesk: {percent}% off {title} ({kind.ToString().ToLowerInvariant()})", 255);

    private static int Clamp(int pct, int max) => Math.Clamp(pct, MinPercent, max);
    private static string Units(int n) => n == 1 ? "unit" : "units";
    private static string Verb(int n) => n == 1 ? "is" : "are";
    private static string Pace(decimal daily) => daily == 0 ? "no sales" : $"{daily.ToString("0.#", CultureInfo.InvariantCulture)} a day";
}
