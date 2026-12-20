using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 20: a sales rep. Orders that use the rep's code, or come from a wholesale account the rep looks after, earn the rep
/// a commission at the rep's rate.
public sealed class SalesRep : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public string Code { get; set; } = "";              // the store discount code that credits the rep: RIYA10
    public decimal CommissionPercent { get; set; }      // 0 to 50
    public bool Active { get; set; } = true;
    public bool Sample { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// Day 20: a trade buyer (a shop, a groomer, a vet) who reorders. The reorder rhythm is set by hand, or learned from the
/// gaps between their orders; when the next order is due the team is alerted once.
public sealed class WholesaleAccount : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public string BusinessName { get; set; } = "";
    public Guid? RepId { get; set; }
    public int? ReorderEveryDays { get; set; }          // null: learned from the order history
    public string? Terms { get; set; }                  // "Net 30"
    public string? Notes { get; set; }
    public bool Active { get; set; } = true;
    public bool Sample { get; set; }
    public DateTime? LastAlertedAt { get; set; }        // the team was told the account is due
    public DateTime? LastRemindedAt { get; set; }       // the buyer was sent a reorder reminder
    public DateTime CreatedAt { get; set; }
}

public enum CommissionStatus { Pending, Paid, Void }

/// Day 20: what one order earns one rep. Kept in step with the order (refunds, edits, a cancellation) while Pending; once
/// Paid it no longer changes, and a later change to the order is noted on it for the team to settle by hand.
public sealed class Commission : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid OrderId { get; set; }
    public Guid RepId { get; set; }
    public string Via { get; set; } = "";               // "code RIYA10" or "account"
    public decimal Percent { get; set; }                // the rep's rate when the order arrived
    public decimal Basis { get; set; }                  // the order's net: total less refunds
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public CommissionStatus Status { get; set; }
    public string? Note { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? PaidBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
