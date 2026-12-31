using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Payments;

/// Day 22: grants and revokes access, and tells the access provider. A provider that fails doesn't undo the grant: the
/// grant is kept with ProviderState Failed, and a manager presses Retry sync.
public sealed class AccessKeeper(CrmDb db, IAccessProvider provider, TimeProvider clock)
{
    /// The payment's grant, made once: a second call for the same payment returns the first grant.
    public async Task<(AccessGrant Grant, bool Created)> GrantAsync(Workspace ws, PaymentRecord p, int? days, CancellationToken ct)
    {
        var existing = await db.AccessGrants.FirstOrDefaultAsync(g => g.PaymentId == p.Id, ct)
            ?? db.AccessGrants.Local.FirstOrDefault(g => g.PaymentId == p.Id);
        if (existing is not null) return (existing, false);
        var now = clock.GetUtcNow().UtcDateTime;
        var grant = new AccessGrant
        {
            // Day 36: the payment's own id. A delivery that failed after the provider was told is applied again, and tells it
            // about the same grant (X-GrowthDesk-Delivery), not about a second one.
            Id = p.Id,
            OfferId = p.OfferId, OfferName = p.OfferName, PaymentId = p.Id, ContactId = p.ContactId, Name = p.Name, Email = p.Email,
            Status = GrantStatus.Active, GrantedAt = now, EndsAt = PaymentRules.EndsAt(now, days), Provider = provider.Describe(ws.Slug),
            Sample = p.Sample,
        };
        db.AccessGrants.Add(grant);
        await SyncAsync(ws, grant, ct);
        return (grant, true);
    }

    public async Task<bool> RevokeAsync(Workspace ws, AccessGrant grant, string reason, string by, CancellationToken ct)
    {
        if (grant.Status == GrantStatus.Revoked) return false;
        grant.Status = GrantStatus.Revoked;
        grant.RevokedAt = clock.GetUtcNow().UtcDateTime;
        grant.RevokedReason = PaymentRules.Cut(reason, 200);
        grant.RevokedBy = PaymentRules.Cut(by, 256);
        await SyncAsync(ws, grant, ct);
        return true;
    }

    /// Tells the provider the grant's current state: access.granted while active, access.revoked once revoked.
    public async Task SyncAsync(Workspace ws, AccessGrant grant, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var revoked = grant.Status == GrantStatus.Revoked;
        var result = await provider.SendAsync(ws.Slug, new AccessChange(revoked ? "access.revoked" : "access.granted", grant.Id, ws.Slug,
            grant.OfferId, grant.OfferName, grant.Name, grant.Email, grant.EndsAt, revoked ? grant.RevokedReason : null, grant.Sample, now), ct);
        grant.Provider = provider.Describe(ws.Slug);
        grant.ProviderState = result.State;
        grant.ProviderNote = PaymentRules.Cut(result.Note, 300);
        grant.ProviderSyncedAt = result.State == "Synced" ? now : grant.ProviderSyncedAt;
    }
}

/// Day 22: applies one Razorpay webhook from the commerce queue (Source = Razorpay). Every step checks what is already
/// recorded first, so the same payment, failure or refund applied twice changes nothing the second time; on top of that,
/// the queue stores a delivery once by its x-razorpay-event-id, and a payment has at most one grant (a unique index).
public sealed class PaymentHandler(CrmDb db, AccessKeeper keeper, TimeProvider clock)
{
    public async Task<Applied> ApplyAsync(Workspace ws, CommerceEvent ev, CancellationToken ct)
    {
        var e = PaymentRules.Parse(ev.Payload);
        return e.Event switch
        {
            "payment_link.paid" or "payment.captured" => await PaidAsync(ws, e, ct),
            "payment.failed" => await FailedAsync(e, ct),
            "refund.processed" => await RefundAsync(ws, e, ct),
            "payment_link.cancelled" => await ClosedAsync(e, PaymentStatus.Cancelled, ct),
            "payment_link.expired" => await ClosedAsync(e, PaymentStatus.Expired, ct),
            _ => new Applied(true, $"GrowthDesk doesn't use {e.Event} events."),
        };
    }

    private async Task<PaymentRecord?> FindAsync(RzpEvent e, CancellationToken ct)
    {
        if (PaymentRules.OurPaymentId(e) is { } id && await db.Payments.FirstOrDefaultAsync(p => p.Id == id, ct) is { } byId) return byId;
        if (e.Link is { } link && await db.Payments.FirstOrDefaultAsync(p => p.LinkId == link.Id, ct) is { } byLink) return byLink;
        var payId = e.Payment?.Id ?? e.Refund?.PaymentId;
        return payId is null ? null : await db.Payments.FirstOrDefaultAsync(p => p.PaymentId == payId, ct);
    }

    private static bool Settled(PaymentStatus s) => s is PaymentStatus.Paid or PaymentStatus.PartlyRefunded or PaymentStatus.Refunded;

    private async Task<Applied> PaidAsync(Workspace ws, RzpEvent e, CancellationToken ct)
    {
        var p = await FindAsync(e, ct);
        if (p is null) return new Applied(true, $"{e.Event}: not a payment link GrowthDesk made, so skipped.");
        var pay = e.Payment;
        if (Settled(p.Status))
            return pay is null || p.PaymentId == pay.Id
                ? new Applied(true, $"Already applied: {p.Name}'s payment for {p.OfferName} was recorded before.")
                : new Applied(true, $"A second payment ({pay.Id}) on a link already paid; refund it in Razorpay if it was taken twice.");

        var now = clock.GetUtcNow().UtcDateTime;
        var paid = pay?.Amount ?? e.Link?.AmountPaid ?? 0;
        if (paid < p.AmountMinor)
        {
            p.LastError = $"Paid {PaymentRules.Money(paid, p.Currency)} of {PaymentRules.Money(p.AmountMinor, p.Currency)}.";
            p.UpdatedAt = now;
            return new Applied(false, $"{p.LastError} No access until it is paid in full.");
        }
        p.Status = PaymentStatus.Paid;
        p.PaymentId = pay?.Id ?? p.PaymentId;
        p.Method = pay?.Method ?? p.Method;
        p.PaidAt = pay?.CreatedAt ?? e.CreatedAt ?? now;
        p.Email ??= pay?.Email?.ToLowerInvariant();
        p.Phone ??= pay?.Contact;
        p.LastError = null;
        p.UpdatedAt = now;
        var contact = await ContactAsync(ws, p, ct);
        p.ContactId ??= contact?.Id;

        var offer = await db.AccessOffers.AsNoTracking().FirstOrDefaultAsync(o => o.Id == p.OfferId, ct);
        var (grant, _) = await keeper.GrantAsync(ws, p, offer?.AccessDays, ct);
        var until = grant.EndsAt is { } end ? $" until {end:d MMM yyyy}" : "";
        return new Applied(false, $"{p.Name} paid {PaymentRules.Money(paid, p.Currency)}{(p.Method is null ? "" : $" by {p.Method}")}; " +
            $"access to {p.OfferName} granted{until}. Provider: {grant.ProviderState}.");
    }

    private async Task<Applied> FailedAsync(RzpEvent e, CancellationToken ct)
    {
        var p = await FindAsync(e, ct);
        if (p is null) return new Applied(true, "payment.failed: not a payment link GrowthDesk made, so skipped.");
        if (Settled(p.Status)) return new Applied(true, $"An attempt failed after {p.Name} had paid; access stays as it is.");
        if (p.Status is PaymentStatus.Cancelled or PaymentStatus.Expired) return new Applied(true, "An attempt failed on a closed link.");
        p.Status = PaymentStatus.Failed;
        p.FailedAttempts++;
        p.LastError = PaymentRules.Cut(e.Payment?.Error ?? "The payment failed.", 300);
        p.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        return new Applied(false, $"{p.Name}'s attempt failed: {p.LastError} No access; the link stays open for another try.");
    }

    private async Task<Applied> RefundAsync(Workspace ws, RzpEvent e, CancellationToken ct)
    {
        var r = e.Refund ?? throw new System.Text.Json.JsonException("refund.processed without a refund.");
        var p = await FindAsync(e, ct);
        if (p is null) return new Applied(true, $"Refund {r.Id}: not for a payment GrowthDesk made, so skipped.");
        if (!Settled(p.Status))
            // the refund overtook its payment: wait, the queue tries again
            throw new CommerceNotReadyException($"Refund {r.Id} arrived before its payment was applied; trying again shortly.");
        if (p.RefundIds.Contains(r.Id)) return new Applied(true, $"Refund {r.Id} was counted before.");

        p.RefundIds = [.. p.RefundIds, r.Id];
        p.RefundedMinor += r.Amount;
        p.Status = PaymentRules.AfterRefund(p.AmountMinor, p.RefundedMinor);
        p.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        var money = PaymentRules.Money(r.Amount, r.Currency);
        if (p.Status == PaymentStatus.PartlyRefunded)
            return new Applied(false, $"{money} refunded to {p.Name}; part of the payment, so access stays.");

        var grant = await db.AccessGrants.FirstOrDefaultAsync(g => g.PaymentId == p.Id, ct);
        if (grant is null || !await keeper.RevokeAsync(ws, grant, "Refunded in full", "Razorpay", ct))
            return new Applied(false, $"{money} refunded to {p.Name}; refunded in full (no active access to revoke).");
        return new Applied(false, $"{money} refunded to {p.Name}; refunded in full, so access to {p.OfferName} was revoked. Provider: {grant.ProviderState}.");
    }

    private async Task<Applied> ClosedAsync(RzpEvent e, PaymentStatus to, CancellationToken ct)
    {
        var p = await FindAsync(e, ct);
        if (p is null) return new Applied(true, $"{e.Event}: not a payment link GrowthDesk made, so skipped.");
        if (p.Status is not (PaymentStatus.LinkSent or PaymentStatus.Failed)) return new Applied(true, $"The link was already {p.Status}.");
        p.Status = to;
        p.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        return new Applied(false, $"{p.Name}'s link for {p.OfferName} was {to.ToString().ToLowerInvariant()} unpaid.");
    }

    /// The payer as a contact: found by email, then phone, or made (source Razorpay). Tagged "member".
    private async Task<Contact?> ContactAsync(Workspace ws, PaymentRecord p, CancellationToken ct)
    {
        if (p.ContactId is { } id && await db.Contacts.FirstOrDefaultAsync(c => c.Id == id, ct) is { } known) return Tag(known);
        var email = p.Email?.Trim().ToLowerInvariant();
        if (email is not { Length: > 3 and <= 256 } || !email.Contains('@')) email = null;
        var phone = PhoneNumbers.Normalize(p.Phone, ws.DefaultCountry);
        if (email is null && phone is null) return null;
        var contact = email is null ? null : await db.Contacts.FirstOrDefaultAsync(c => c.Email == email, ct);
        if (contact is null && phone is not null) contact = await db.Contacts.FirstOrDefaultAsync(c => c.Phone == phone, ct);
        if (contact is not null) return Tag(contact);

        var now = clock.GetUtcNow().UtcDateTime;
        var parts = p.Name.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        contact = new Contact
        {
            FirstName = PaymentRules.Cut(parts.FirstOrDefault() ?? "Customer", 80), LastName = PaymentRules.Cut(parts.ElementAtOrDefault(1) ?? "", 80),
            Email = email, Phone = phone, Source = PaymentRules.Razorpay, Tags = ["member"], CreatedAt = now, UpdatedAt = now,
        };
        db.Contacts.Add(contact);
        return contact;

        static Contact Tag(Contact c)
        {
            if (!c.Tags.Contains("member")) c.Tags = [.. c.Tags, "member"];
            return c;
        }
    }
}
