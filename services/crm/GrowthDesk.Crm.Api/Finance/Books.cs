namespace GrowthDesk.Crm.Api.Finance;

/// Amounts are in the books' own currency.
public sealed record BooksInvoice(string Id, string Number, string Customer, DateOnly Date, DateOnly? DueOn, decimal Total, decimal Balance);
public sealed record BooksPayment(DateOnly Date, decimal Amount);
public sealed record BooksExpense(DateOnly Date, string Account, decimal Amount);

/// Invoices, Payments and Expenses are dated From to To, both included. Open is every sent invoice that isn't fully paid,
/// whatever its date.
public sealed record BooksData(string Company, string Currency, IReadOnlyList<BooksInvoice> Invoices, IReadOnlyList<BooksPayment> Payments,
    IReadOnlyList<BooksExpense> Expenses, IReadOnlyList<BooksInvoice> Open);

/// The books couldn't be read, in words a person can act on.
public sealed class BooksException(string message) : Exception(message);

/// Day 32: the accounting system, read only. The tests replace it with a fake; Xero would be another one of these.
public interface IBooks
{
    /// True when this workspace's books are connected.
    bool Configured(string slug);
    /// The same whole picture or a BooksException, never a part of it: a missing page would be a wrong total.
    Task<BooksData> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct);
}
