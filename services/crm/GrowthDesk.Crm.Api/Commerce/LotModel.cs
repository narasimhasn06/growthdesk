using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 19: a supplier's batch of one variant, received into stock. Orders take from lots first-expiry-first (FEFO), so
/// every unit sold can be traced back to the lot it came from, and a lot can be traced forward to the orders and
/// customers it reached. Recalled lots are never allocated again.
public enum LotStatus { Active, Recalled }

public sealed class Lot : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Code { get; set; } = "";              // GrowthDesk's lot number, unique per workspace: NP-SAL-200-261220
    public Guid VariantId { get; set; }
    public string Supplier { get; set; } = "";
    public string? SupplierRef { get; set; }            // the supplier's own batch number, as printed on their paperwork
    public DateOnly ReceivedOn { get; set; }
    public DateOnly? BestBefore { get; set; }
    public int Received { get; set; }
    public int Allocated { get; set; }                  // units sold from it, kept with every allocation and release
    public LotStatus Status { get; set; }
    public DateTime? RecalledAt { get; set; }
    public string? RecallReason { get; set; }
    public string? RecalledBy { get; set; }
    public string? Notes { get; set; }
    public bool Sample { get; set; }                    // made by the "Sample lots" button
    public DateTime CreatedAt { get; set; }

    public int Remaining => Math.Max(0, Received - Allocated);
}

/// Day 19: units of one order line taken from one lot.
public sealed class LotAllocation : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid LotId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public int Quantity { get; set; }
    public DateTime AllocatedAt { get; set; }
}

/// Day 19: one recall message to one customer, as the send check decided it (Queued, Deferred or Blocked).
public sealed class RecallNotice : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid LotId { get; set; }
    public Guid ContactId { get; set; }
    public ConsentChannel Channel { get; set; }
    public Guid? OutboundId { get; set; }
    public string Verdict { get; set; } = "";           // Allowed, Deferred, Blocked
    public string Reason { get; set; } = "";
    public DateTime At { get; set; }
    public string By { get; set; } = "";
}
