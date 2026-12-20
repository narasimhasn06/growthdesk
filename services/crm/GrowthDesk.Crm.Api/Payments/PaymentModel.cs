using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Payments;

/// Day 22: something a customer pays for and gets access to: a course, a club, a members' area. AccessDays is how long a
/// payment gives access; null means until it is revoked (a refund, or by hand). Amounts are in the currency's minor unit
/// (paise for INR), as Razorpay counts them.
public sealed class AccessOffer : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = PaymentRules.Inr;
    public int? AccessDays { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// LinkSent: a payment link is out and nothing has come back. Failed: an attempt failed; the link stays open for another try.
/// Paid: Razorpay captured it. PartlyRefunded / Refunded: money went back. Cancelled / Expired: the link closed unpaid.
public enum PaymentStatus { LinkSent, Failed, Paid, PartlyRefunded, Refunded, Cancelled, Expired }

/// Day 22: one payment link and what became of it. LinkId is Razorpay's plink_…, PaymentId its pay_… once one succeeds.
/// RefundIds keeps the refunds already counted, so a refund event that arrives twice is counted once.
public sealed class PaymentRecord : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid OfferId { get; set; }
    public string OfferName { get; set; } = "";
    public Guid? ContactId { get; set; }
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = PaymentRules.Inr;
    public PaymentStatus Status { get; set; }
    public string? LinkId { get; set; }
    public string? LinkUrl { get; set; }
    public string? PaymentId { get; set; }
    public string? Method { get; set; }              // card, upi, netbanking…
    public long RefundedMinor { get; set; }
    public List<string> RefundIds { get; set; } = [];
    public int FailedAttempts { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? PaidAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool Sample { get; set; }
}

public enum GrantStatus { Active, Revoked }

/// Day 22: access one payment gave. One grant per payment (a unique index), so a payment applied twice grants once.
/// ProviderState says whether the access provider has been told: Synced, Failed (Retry sync) or Off (GrowthDesk only).
public sealed class AccessGrant : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid OfferId { get; set; }
    public string OfferName { get; set; } = "";
    public Guid? PaymentId { get; set; }
    public Guid? ContactId { get; set; }
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public GrantStatus Status { get; set; }
    public DateTime GrantedAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }
    public string? RevokedBy { get; set; }
    public string Provider { get; set; } = "";
    public string ProviderState { get; set; } = "";
    public string? ProviderNote { get; set; }
    public DateTime? ProviderSyncedAt { get; set; }
    public bool Sample { get; set; }
}
