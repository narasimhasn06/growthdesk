using System.Globalization;
using GrowthDesk.Crm.Api.Assistant;

namespace GrowthDesk.Crm.Api.Finance;

/// One week's money.
public sealed record WeekMoney(int Invoices, decimal Invoiced, int Payments, decimal Received, int Expenses, decimal Spent);
public sealed record OverdueInvoice(string Number, string Customer, decimal Balance, int Days);
public sealed record DueInvoice(string Number, string Customer, decimal Balance, DateOnly DueOn);

/// Everything the finance report says, counted before a word is written.
public sealed record FinanceFacts(string Business, string Currency, DateOnly WeekStart, WeekMoney Week, WeekMoney Before,
    IReadOnlyList<(string Account, decimal Amount)> TopSpending, int OpenCount, decimal OpenTotal, IReadOnlyList<OverdueInvoice> Overdue,
    IReadOnlyList<DueInvoice> DueSoon)
{
    public decimal OverdueTotal => Overdue.Sum(i => i.Balance);
    public DateOnly WeekEnd => WeekStart.AddDays(6);
}

/// Day 32: the finance report's rules. Pure. No AI writes here: a wrong amount is worse than a dull sentence (ADR 0015).
public static class FinanceRules
{
    public const int MinHour = 5, MaxHour = 20;
    public const int MaxAttempts = 3;
    public const int DueSoonDays = 7;
    public const int TopAccounts = 3, ListRows = 8;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// From its hour to the end of that day: a weekly report may come late, unlike the morning's.
    public static bool IsDue(DateTime local, int day, int hour) => (int)local.DayOfWeek == day && local.Hour >= hour;

    /// The Monday of the last whole week (Monday to Sunday) before this day.
    public static DateOnly LastWeek(DateOnly today) => today.AddDays(-((int)today.DayOfWeek + 6) % 7 - 7);

    public static FinanceFacts Count(string business, BooksData b, DateOnly weekStart, DateOnly today)
    {
        WeekMoney Week(DateOnly from)
        {
            bool In(DateOnly d) => d >= from && d < from.AddDays(7);
            var invoices = b.Invoices.Where(i => In(i.Date)).ToList();
            var payments = b.Payments.Where(p => In(p.Date)).ToList();
            var expenses = b.Expenses.Where(x => In(x.Date)).ToList();
            return new(invoices.Count, invoices.Sum(i => i.Total), payments.Count, payments.Sum(p => p.Amount), expenses.Count, expenses.Sum(x => x.Amount));
        }
        var top = b.Expenses.Where(x => x.Date >= weekStart && x.Date < weekStart.AddDays(7)).GroupBy(x => x.Account)
            .Select(g => (Account: g.Key, Amount: g.Sum(x => x.Amount))).OrderByDescending(x => x.Amount).ThenBy(x => x.Account, StringComparer.Ordinal)
            .Take(TopAccounts).ToList();
        var overdue = b.Open.Where(i => i.DueOn < today)
            .Select(i => new OverdueInvoice(i.Number, i.Customer, i.Balance, today.DayNumber - i.DueOn!.Value.DayNumber))
            .OrderByDescending(i => i.Days).ThenByDescending(i => i.Balance).ToList();
        var soon = b.Open.Where(i => i.DueOn >= today && i.DueOn <= today.AddDays(DueSoonDays))
            .Select(i => new DueInvoice(i.Number, i.Customer, i.Balance, i.DueOn!.Value)).OrderBy(i => i.DueOn).ThenByDescending(i => i.Balance).ToList();
        return new(business, b.Currency, weekStart, Week(weekStart), Week(weekStart.AddDays(-7)), top, b.Open.Count, b.Open.Sum(i => i.Balance), overdue, soon);
    }

    /// Two or three sentences, totals only.
    public static string Opening(FinanceFacts f)
    {
        var (week, s) = (f.Week, new List<string>());
        if (week.Invoices + week.Payments + week.Expenses == 0) s.Add("Nothing was recorded last week.");
        else
        {
            var left = week.Received - week.Spent;
            s.Add($"{M(f, week.Received)} came in and {M(f, week.Spent)} went out last week" +
                (left == 0 ? "." : $": {M(f, Math.Abs(left))} {(left > 0 ? "more in than out" : "more out than in")}."));
        }
        if (f.Overdue.Count > 0)
            s.Add($"{Count(f.Overdue.Count, "invoice is", "invoices are")} overdue, {M(f, f.OverdueTotal)} in all, " +
                $"{(f.Overdue.Count == 1 ? "" : "the oldest ")}by {Count(f.Overdue[0].Days, "day", "days")}.");
        else s.Add("No invoice is overdue.");
        if (f.DueSoon.Count > 0) s.Add($"{M(f, f.DueSoon.Sum(i => i.Balance))} falls due in the next {DueSoonDays} days.");
        return string.Join(" ", s);
    }

    /// For the email and the page. Customers' names are in here.
    public static List<BriefingSection> Sections(FinanceFacts f)
    {
        var sections = new List<BriefingSection>
        {
            new($"Last week, {Range(f.WeekStart)}", "",
            [
                Line(f, "Invoiced", f.Week.Invoiced, f.Before.Invoiced, Count(f.Week.Invoices, "invoice", "invoices")),
                Line(f, "Received", f.Week.Received, f.Before.Received, Count(f.Week.Payments, "payment", "payments")),
                Line(f, "Spent", f.Week.Spent, f.Before.Spent, Count(f.Week.Expenses, "expense", "expenses")),
            ]),
        };
        if (f.TopSpending.Count > 0) sections.Add(new("Most spent on", "", f.TopSpending.Select(x => $"{x.Account}: {M(f, x.Amount)}").ToList()));
        sections.Add(new("Overdue", "", f.Overdue.Count == 0 ? ["Nothing is overdue."]
            : More(f.Overdue.Select(i => $"{i.Customer}, {i.Number}: {M(f, i.Balance)}, {Count(i.Days, "day", "days")} late"), f.Overdue.Count)));
        sections.Add(new($"Due in the next {DueSoonDays} days", "", f.DueSoon.Count == 0 ? ["Nothing falls due."]
            : More(f.DueSoon.Select(i => $"{i.Customer}, {i.Number}: {M(f, i.Balance)}, due {BriefingRules.DayName(i.DueOn)}"), f.DueSoon.Count)));
        sections.Add(new("Still to be paid by customers", "", [f.OpenCount == 0 ? "Nothing." : $"{M(f, f.OpenTotal)} on {Count(f.OpenCount, "invoice", "invoices")}"]));
        return sections;
    }

    public static string EmailBody(FinanceFacts f, string opening, string appBase) =>
        $"{f.Business}: the week of {Range(f.WeekStart)}.\n\n{opening}\n\n" +
        string.Join("\n\n", Sections(f).Select(s => $"{s.Title.ToUpperInvariant()}\n{string.Join("\n", s.Lines.Select(l => $"- {l}"))}")) +
        $"\n\nRead from Zoho Books, in {f.Currency}. Bills, credit notes and refunds are not in it.\nChange the day or switch this off: {appBase}/assistant\n";

    /// Telegram and Slack: totals only.
    public static string TelegramText(FinanceFacts f, string opening, string appBase) =>
        $"💰 {f.Business}, week of {Range(f.WeekStart)}\n{opening}\n{appBase}/assistant";

    public static string Range(DateOnly weekStart)
    {
        var end = weekStart.AddDays(6);
        string D(DateOnly d, string format) => d.ToString(format, CultureInfo.InvariantCulture);
        return weekStart.Year != end.Year ? $"{D(weekStart, "d MMMM yyyy")} to {D(end, "d MMMM yyyy")}"
            : weekStart.Month != end.Month ? $"{D(weekStart, "d MMMM")} to {D(end, "d MMMM yyyy")}" : $"{weekStart.Day} to {D(end, "d MMMM yyyy")}";
    }

    public static string Money(decimal value, string currency) => $"{currency} {value.ToString("#,##0.00", CultureInfo.InvariantCulture)}".Trim();

    private static string M(FinanceFacts f, decimal value) => Money(value, f.Currency);
    private static string Line(FinanceFacts f, string what, decimal now, decimal before, string count) => $"{what}: {M(f, now)} ({count}); the week before {M(f, before)}";
    private static List<string> More(IEnumerable<string> lines, int count) =>
        [.. lines.Take(ListRows), .. count > ListRows ? new[] { $"and {count - ListRows} more" } : []];
    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
