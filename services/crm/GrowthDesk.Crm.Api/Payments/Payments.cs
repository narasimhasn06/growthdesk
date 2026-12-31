using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Payments;

public sealed record OfferRow(Guid Id, string Name, string? Description, long AmountMinor, string Amount, string Currency, int? AccessDays,
    bool Active, int Paid, int Members, string Revenue);
public sealed record PaymentRow(Guid Id, Guid OfferId, string OfferName, Guid? ContactId, string Name, string? Email, string? Phone,
    long AmountMinor, string Amount, string Currency, string Status, string? LinkId, string? LinkUrl, string? PaymentId, string? Method,
    long RefundedMinor, string? Refunded, int FailedAttempts, string? LastError, DateTime CreatedAt, string CreatedBy, DateTime? PaidAt,
    bool Sample, Guid? GrantId);
public sealed record GrantRow(Guid Id, Guid OfferId, string OfferName, Guid? PaymentId, Guid? ContactId, string Name, string? Email,
    string State, DateTime GrantedAt, DateTime? EndsAt, DateTime? RevokedAt, string? RevokedReason, string? RevokedBy, string Provider,
    string ProviderState, string? ProviderNote, bool Sample);
public sealed record PaymentEventRow(Guid Id, string Topic, string Status, DateTime ReceivedAt, DateTime? ProcessedAt, int Attempts,
    string? Note, bool Sample, string DeliveryId);
public sealed record PaymentsOverview(bool KeysSet, bool WebhookSecretSet, bool TestKeys, string HookPath, string PublicBaseUrl,
    IReadOnlyList<string> Events, string Provider, int PaidCount, string Revenue, int Members, IReadOnlyList<OfferRow> Offers,
    IReadOnlyList<PaymentRow> Payments, IReadOnlyList<GrantRow> Grants, IReadOnlyList<PaymentEventRow> Deliveries);

public sealed record OfferBody(string? Name, string? Description, decimal? Amount, int? AccessDays, bool? Active);
public sealed record LinkBody(Guid? OfferId, Guid? ContactId, string? Name, string? Email, string? Phone);
public sealed record RevokeBody(string? Reason);
public sealed record PaymentSampleBody(string? Kind);
public sealed record PaymentSampleResult(string Kind, IReadOnlyList<string> Steps, PaymentRow Payment);

/// Day 22: payments and access. A manager sends a Razorpay payment link for an offer; Razorpay's webhooks come back
/// through the commerce queue (stored once, retried, dead-lettered) and PaymentHandler turns them into access granted or
/// revoked. Members read; managers change.
public sealed class PaymentService(CrmDb db, WorkspaceAccess access, IRazorpay razorpay, IAccessProvider provider, AccessKeeper keeper,
    IAuditLog audit, IConfiguration config, TimeProvider clock)
{
    /// The events to tick on Razorpay's webhook screen.
    public static readonly IReadOnlyList<string> SubscribeTo =
        ["payment_link.paid", "payment.failed", "refund.processed", "payment_link.cancelled", "payment_link.expired"];

    private async Task<Workspace> Ws(CancellationToken ct) => await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

    // ---- reading ----

    public async Task<PaymentsOverview> OverviewAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var offers = await db.AccessOffers.AsNoTracking().OrderByDescending(o => o.Active).ThenBy(o => o.Name).ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking().OrderByDescending(p => p.CreatedAt).Take(200).ToListAsync(ct);
        var grants = await db.AccessGrants.AsNoTracking().OrderByDescending(g => g.GrantedAt).Take(200).ToListAsync(ct);
        var grantByPayment = grants.Where(g => g.PaymentId != null).GroupBy(g => g.PaymentId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
        var settled = await db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Paid || p.Status == PaymentStatus.PartlyRefunded || p.Status == PaymentStatus.Refunded)
            .Select(p => new { p.OfferId, p.AmountMinor, p.RefundedMinor, p.Sample }).ToListAsync(ct);
        var active = await db.AccessGrants.AsNoTracking().Where(g => g.Status == GrantStatus.Active && (g.EndsAt == null || g.EndsAt > now))
            .Select(g => new { g.OfferId, g.Email }).ToListAsync(ct);
        var events = await db.CommerceEvents.AsNoTracking().Where(e => e.Source == PaymentRules.Razorpay)
            .OrderByDescending(e => e.ReceivedAt).Take(50).ToListAsync(ct);

        var offerRows = offers.Select(o =>
        {
            var paid = settled.Where(s => s.OfferId == o.Id).ToList();
            return new OfferRow(o.Id, o.Name, o.Description, o.AmountMinor, PaymentRules.Money(o.AmountMinor, o.Currency), o.Currency, o.AccessDays,
                o.Active, paid.Count, active.Count(a => a.OfferId == o.Id),
                PaymentRules.Money(paid.Sum(s => s.AmountMinor - s.RefundedMinor), o.Currency));
        }).ToList();
        var keyId = config[PaymentRules.KeyIdKey(ws.Slug)] ?? "";
        return new PaymentsOverview(
            razorpay.Configured(ws.Slug), !string.IsNullOrEmpty(config[PaymentRules.WebhookSecretKey(ws.Slug)]),
            keyId.StartsWith("rzp_test_", StringComparison.Ordinal), $"{PaymentRules.HookPrefix}/{ws.Slug}",
            (config["Commerce:PublicBaseUrl"] ?? "").TrimEnd('/'), SubscribeTo, provider.Describe(ws.Slug),
            settled.Count, PaymentRules.Money(settled.Sum(s => s.AmountMinor - s.RefundedMinor), PaymentRules.Inr),
            active.Select(a => a.Email ?? "").Distinct().Count(),
            offerRows, payments.Select(p => Row(p, grantByPayment.GetValueOrDefault(p.Id))).ToList(), grants.Select(g => Row(g, now)).ToList(),
            events.Select(e => new PaymentEventRow(e.Id, e.Topic, e.Status.ToString(), e.ReceivedAt, e.ProcessedAt, e.Attempts, e.Note, e.Sample,
                e.DeliveryId)).ToList());
    }

    internal static PaymentRow Row(PaymentRecord p, Guid? grantId = null) => new(p.Id, p.OfferId, p.OfferName, p.ContactId, p.Name, p.Email,
        p.Phone, p.AmountMinor, PaymentRules.Money(p.AmountMinor, p.Currency), p.Currency, p.Status.ToString(), p.LinkId, p.LinkUrl, p.PaymentId,
        p.Method, p.RefundedMinor, p.RefundedMinor > 0 ? PaymentRules.Money(p.RefundedMinor, p.Currency) : null, p.FailedAttempts, p.LastError,
        p.CreatedAt, p.CreatedBy, p.PaidAt, p.Sample, grantId);

    internal static GrantRow Row(AccessGrant g, DateTime now) => new(g.Id, g.OfferId, g.OfferName, g.PaymentId, g.ContactId, g.Name, g.Email,
        PaymentRules.GrantState(g.Status, g.EndsAt, now), g.GrantedAt, g.EndsAt, g.RevokedAt, g.RevokedReason, g.RevokedBy, g.Provider,
        g.ProviderState, g.ProviderNote, g.Sample);

    // ---- offers ----

    public async Task<OfferRow> SaveOfferAsync(Guid? id, OfferBody body, CancellationToken ct)
    {
        var offer = id is null ? null : await db.AccessOffers.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new LotProblem(404, "Offer not found.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (offer is not null && body.Name is null)
        {
            // pause or resume only: the rest stays as it is
            offer.Active = body.Active ?? offer.Active;
            offer.UpdatedAt = now;
        }
        else
        {
            // a new offer, or the whole form: every field as sent (no access days = no end)
            var days = body.AccessDays is 0 ? null : body.AccessDays;
            if (PaymentRules.CheckOffer(body.Name, body.Amount, days) is { } problem) throw new LotProblem(400, problem.Message, problem.Field);
            var trimmed = body.Name!.Trim();
            if (await db.AccessOffers.AnyAsync(o => o.Name == trimmed && o.Id != id, ct))
                throw new LotProblem(409, $"There is already an offer called {trimmed}.", "name");
            if (offer is null)
            {
                offer = new AccessOffer { CreatedAt = now };
                db.AccessOffers.Add(offer);
            }
            offer.Name = trimmed;
            offer.Description = string.IsNullOrWhiteSpace(body.Description) ? null : PaymentRules.Cut(body.Description.Trim(), 500);
            offer.AmountMinor = (long)(body.Amount!.Value * 100);
            offer.AccessDays = days;
            offer.Active = body.Active ?? offer.Active;
            offer.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(id is null ? "Create" : "Update", "AccessOffer", offer.Name,
            $"{access.AuditTag} {PaymentRules.Money(offer.AmountMinor, offer.Currency)}, {(offer.AccessDays is null ? "no end" : $"{offer.AccessDays} days")}, {(offer.Active ? "active" : "paused")}");
        return new OfferRow(offer.Id, offer.Name, offer.Description, offer.AmountMinor, PaymentRules.Money(offer.AmountMinor, offer.Currency),
            offer.Currency, offer.AccessDays, offer.Active, 0, 0, PaymentRules.Money(0, offer.Currency));
    }

    // ---- payment links ----

    public async Task<PaymentRow> CreateLinkAsync(LinkBody body, string by, CancellationToken ct)
    {
        var ws = await Ws(ct);
        var offer = body.OfferId is null ? null : await db.AccessOffers.AsNoTracking().FirstOrDefaultAsync(o => o.Id == body.OfferId, ct);
        if (offer is null) throw new LotProblem(400, "Choose an offer.", "offerId");
        if (!offer.Active) throw new LotProblem(409, $"{offer.Name} is paused; switch it on first.", "offerId");
        var (name, email, phone, contactId) = await PayerAsync(ws, body, ct);
        if (!razorpay.Configured(ws.Slug))
            throw new LotProblem(409, "Razorpay keys aren't set for this workspace yet. Add the test keys (see the Day 22 guide), or try the samples.");

        var now = clock.GetUtcNow().UtcDateTime;
        var p = new PaymentRecord
        {
            OfferId = offer.Id, OfferName = offer.Name, ContactId = contactId, Name = name, Email = email, Phone = phone,
            AmountMinor = offer.AmountMinor, Currency = offer.Currency, Status = PaymentStatus.LinkSent, CreatedAt = now, UpdatedAt = now,
            CreatedBy = PaymentRules.Cut(by, 256),
        };
        var reference = PaymentRules.Reference(p.Id);
        RzpLinkCreated link;
        try
        {
            link = await razorpay.CreateLinkAsync(ws.Slug, new RzpLinkRequest(offer.AmountMinor, offer.Currency, $"{offer.Name} · {ws.Name}",
                reference, name, email, phone, now.AddDays(PaymentRules.LinkDays),
                new Dictionary<string, string> { [PaymentRules.NoteKey] = reference, ["workspace"] = ws.Slug, ["offer"] = PaymentRules.Cut(offer.Name, 200) }), ct);
        }
        catch (RazorpayException ex) { throw new LotProblem(502, ex.Message); }
        p.LinkId = link.Id;
        p.LinkUrl = link.ShortUrl;
        db.Payments.Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("PaymentLink", "Payment", offer.Name, $"{access.AuditTag} {PaymentRules.Money(p.AmountMinor, p.Currency)} for {name}: {link.Id}");
        return Row(p);
    }

    /// Who pays: a contact of the workspace, or a name with an email or phone.
    private async Task<(string Name, string? Email, string? Phone, Guid? ContactId)> PayerAsync(Workspace ws, LinkBody body, CancellationToken ct)
    {
        if (body.ContactId is { } cid)
        {
            var c = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cid, ct) ?? throw new LotProblem(404, "Contact not found.");
            if (c.Email is null && c.Phone is null) throw new LotProblem(400, "This contact has no email or phone for the payment page.", "contactId");
            return (PaymentRules.Cut($"{c.FirstName} {c.LastName}".Trim(), 120), c.Email, c.Phone, c.Id);
        }
        var name = body.Name?.Trim();
        if (name is not { Length: >= 2 and <= 120 }) throw new LotProblem(400, "Name: 2 to 120 characters.", "name");
        var email = string.IsNullOrWhiteSpace(body.Email) ? null : body.Email.Trim().ToLowerInvariant();
        if (email is not null && (email.Length > 256 || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@')))
            throw new LotProblem(400, "Email: an address like name@example.com.", "email");
        string? phone = null;
        if (!string.IsNullOrWhiteSpace(body.Phone))
            phone = PhoneNumbers.Normalize(body.Phone, "IN") ?? throw new LotProblem(400, "Phone: a number Razorpay can text, like +91 98765 43210.", "phone");
        if (email is null && phone is null) throw new LotProblem(400, "Give an email or a phone for the payment page.", "email");
        var known = email is null ? null : await db.Contacts.AsNoTracking().Where(c => c.Email == email).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        return (name, email, phone, known);
    }

    // ---- access by hand ----

    public async Task<GrantRow> RevokeAsync(Guid id, string? reason, string by, CancellationToken ct)
    {
        var ws = await Ws(ct);
        var grant = await db.AccessGrants.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw new LotProblem(404, "Access grant not found.");
        if (grant.Status == GrantStatus.Revoked) throw new LotProblem(409, "This access was already revoked.");
        var why = string.IsNullOrWhiteSpace(reason) ? "Revoked by hand" : PaymentRules.Cut(reason.Trim(), 200);
        await keeper.RevokeAsync(ws, grant, why, by, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Revoke", "AccessGrant", grant.OfferName, $"{access.AuditTag} {grant.Name}: {why}; provider {grant.ProviderState}");
        return Row(grant, clock.GetUtcNow().UtcDateTime);
    }

    public async Task<GrantRow> RetrySyncAsync(Guid id, CancellationToken ct)
    {
        var ws = await Ws(ct);
        // Day 36: the row is locked until the provider has answered, so the second press of a double click finds it synced
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var wsId = ws.Id;
        var grant = (await db.AccessGrants.FromSql($"SELECT * FROM crm.access_grants WHERE \"Id\" = {id} AND \"WorkspaceId\" = {wsId} FOR UPDATE")
            .IgnoreQueryFilters().ToListAsync(ct)).SingleOrDefault() ?? throw new LotProblem(404, "Access grant not found.");
        if (grant.ProviderState == "Synced") throw new LotProblem(409, "The provider already has this.");
        await keeper.SyncAsync(ws, grant, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await audit.WriteAsync("Sync", "AccessGrant", grant.OfferName, $"{access.AuditTag} {grant.Name}: {grant.ProviderState}");
        return Row(grant, clock.GetUtcNow().UtcDateTime);
    }

    // ---- samples ----

    public static readonly IReadOnlyList<string> SampleKinds = ["paid", "failed", "refund", "duplicate"];

    /// A sample payment for the first active offer (the demo offers are added when there are none), and Razorpay-shaped
    /// deliveries for it through the same queue, duplicate check and handler as real ones. Nothing reaches Razorpay.
    ///   paid: the link is paid, access is granted.
    ///   failed: an attempt fails (card declined), no access; then it is paid, access is granted.
    ///   refund: paid, then refunded in full: access is revoked.
    ///   duplicate: the paid event twice with the same event id (stored once), then payment.captured for the same payment
    ///   (stored, but changes nothing): one payment, one grant.
    public async Task<PaymentSampleResult> SamplesAsync(string? kind, CommerceInbox inbox, CommerceProcessor processor, CancellationToken ct)
    {
        kind = (kind ?? "paid").Trim().ToLowerInvariant();
        if (!SampleKinds.Contains(kind)) throw new LotProblem(400, $"Kind: {string.Join(", ", SampleKinds)}.", "kind");
        var ws = await Ws(ct);
        var offer = await DemoOfferAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var who = SampleNames[Random.Shared.Next(SampleNames.Length)];
        var n = Random.Shared.Next(1000, 9999);
        var p = new PaymentRecord
        {
            OfferId = offer.Id, OfferName = offer.Name, Name = who, Email = $"{who.Split(' ')[0].ToLowerInvariant()}.member{n}@example.com",
            AmountMinor = offer.AmountMinor, Currency = offer.Currency, Status = PaymentStatus.LinkSent, CreatedAt = now, UpdatedAt = now,
            CreatedBy = "Sample", Sample = true, LinkId = $"plink_sample{n}{Random.Shared.Next(100, 999)}", LinkUrl = null,
        };
        db.Payments.Add(p);
        await db.SaveChangesAsync(ct);

        var payId = $"pay_sample{n}{Random.Shared.Next(100, 999)}";
        var at = new DateTimeOffset(now).ToUnixTimeSeconds();
        var steps = new List<string>();
        async Task Send(string evt, string body, string? eventId = null, string? label = null)
        {
            var id = eventId ?? $"evt_sample{Guid.NewGuid():N}"[..28];
            var r = await inbox.ReceiveAsync(new CommerceDelivery(id, payId, evt, ws.Slug, PaymentRules.CreatedAt(body), false, body, Sample: true,
                Source: PaymentRules.Razorpay), ct);
            await processor.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct, ws.Id);
            steps.Add($"{label ?? evt}: {r.Outcome}{(r.Outcome == "Duplicate" ? " (not stored again)" : "")}");
        }

        switch (kind)
        {
            case "paid":
                await Send("payment_link.paid", Paid(p, payId, at));
                break;
            case "failed":
                await Send("payment.failed", Failed(p, $"pay_sample{n}000", at), label: "payment.failed (card declined)");
                await Send("payment_link.paid", Paid(p, payId, at + 60), label: "payment_link.paid (second try)");
                break;
            case "refund":
                await Send("payment_link.paid", Paid(p, payId, at));
                await Send("refund.processed", Refund(p, payId, $"rfnd_sample{n}", p.AmountMinor, at + 120));
                break;
            case "duplicate":
                var body = Paid(p, payId, at);
                var evtId = $"evt_sample{n}dup";
                await Send("payment_link.paid", body, evtId);
                await Send("payment_link.paid", body, evtId, "payment_link.paid again, same event id");
                await Send("payment.captured", Captured(p, payId, at), label: "payment.captured for the same payment");
                break;
        }
        db.ChangeTracker.Clear();
        var fresh = await db.Payments.AsNoTracking().FirstAsync(x => x.Id == p.Id, ct);
        var grant = await db.AccessGrants.AsNoTracking().Where(g => g.PaymentId == p.Id).Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
        await audit.WriteAsync("Sample", "Payment", offer.Name, $"{access.AuditTag} {kind}: {fresh.Status}");
        return new PaymentSampleResult(kind, steps, Row(fresh, grant));
    }

    private static readonly string[] SampleNames = ["Asha Rao", "Vikram Nair", "Meera Iyer", "Rohan Das", "Priya Menon", "Kabir Shah"];

    /// The first active offer; the two demo offers are added when the workspace has none.
    private async Task<AccessOffer> DemoOfferAsync(CancellationToken ct)
    {
        var offer = await db.AccessOffers.Where(o => o.Active).OrderBy(o => o.CreatedAt).FirstOrDefaultAsync(ct);
        if (offer is not null) return offer;
        if (await db.AccessOffers.AnyAsync(ct)) throw new LotProblem(409, "Every offer is paused; switch one on for the samples.");
        var now = clock.GetUtcNow().UtcDateTime;
        AccessOffer[] demo =
        [
            new() { Name = "Puppy Training Club (8 weeks)", Description = "Online course: weekly lessons, videos and a members' group.",
                AmountMinor = 149_900, AccessDays = 56, CreatedAt = now, UpdatedAt = now },
            new() { Name = "Treat Tasters' Circle", Description = "Members' area with early tastings and recipes; until cancelled.",
                AmountMinor = 49_900, AccessDays = null, CreatedAt = now.AddSeconds(1), UpdatedAt = now },
        ];
        db.AccessOffers.AddRange(demo);
        await db.SaveChangesAsync(ct);
        return demo[0];
    }

    // Razorpay-shaped bodies (only the fields GrowthDesk reads, plus a few for realism).
    private static Dictionary<string, string> Notes(PaymentRecord p) => new() { [PaymentRules.NoteKey] = PaymentRules.Reference(p.Id) };

    private static object PaymentEntity(PaymentRecord p, string payId, string status, long at, string? error = null) => new Dictionary<string, object?>
    {
        ["id"] = payId, ["entity"] = "payment", ["amount"] = p.AmountMinor, ["currency"] = p.Currency, ["status"] = status, ["method"] = "card",
        ["email"] = p.Email, ["contact"] = null, ["notes"] = Notes(p), ["error_description"] = error, ["amount_refunded"] = 0, ["created_at"] = at,
    };

    private static object LinkEntity(PaymentRecord p, string status, long paid) => new Dictionary<string, object?>
    {
        ["id"] = p.LinkId, ["entity"] = "payment_link", ["reference_id"] = PaymentRules.Reference(p.Id), ["status"] = status,
        ["amount"] = p.AmountMinor, ["amount_paid"] = paid, ["notes"] = Notes(p),
    };

    private static string Envelope(string evt, long at, Dictionary<string, object> payload) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["entity"] = "event", ["account_id"] = "acc_sample", ["event"] = evt, ["contains"] = payload.Keys.ToArray(), ["payload"] = payload, ["created_at"] = at,
    });

    internal static string Paid(PaymentRecord p, string payId, long at) => Envelope("payment_link.paid", at, new()
    {
        ["payment_link"] = new { entity = LinkEntity(p, "paid", p.AmountMinor) }, ["payment"] = new { entity = PaymentEntity(p, payId, "captured", at) },
    });

    internal static string Captured(PaymentRecord p, string payId, long at) => Envelope("payment.captured", at, new()
    {
        ["payment"] = new { entity = PaymentEntity(p, payId, "captured", at) },
    });

    internal static string Failed(PaymentRecord p, string payId, long at) => Envelope("payment.failed", at, new()
    {
        ["payment"] = new { entity = PaymentEntity(p, payId, "failed", at, "Your payment was declined by the bank (sample).") },
    });

    internal static string Refund(PaymentRecord p, string payId, string refundId, long amount, long at) => Envelope("refund.processed", at, new()
    {
        ["refund"] = new { entity = new Dictionary<string, object?> { ["id"] = refundId, ["entity"] = "refund", ["payment_id"] = payId,
            ["amount"] = amount, ["currency"] = p.Currency, ["status"] = "processed", ["notes"] = Notes(p), ["created_at"] = at } },
        ["payment"] = new { entity = PaymentEntity(p, payId, "refunded", at) },
    });
}
