using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 19: keeps an order's lot allocations in line with its lines, so each line holds exactly what is left on it:
/// a new order takes from lots first-expiry-first, a refund or an edit gives units back (newest allocation first), and
/// a cancellation gives them all back. Applying the same order twice changes nothing. Called by CommerceHandler inside
/// the delivery's own save.
public sealed class LotAllocator(CrmDb db, TimeProvider clock)
{
    public async Task<string?> ReconcileAsync(ShopOrder order, IReadOnlyList<ShopOrderLine> lines, IReadOnlyList<ShopOrderLine> gone,
        CancellationToken ct)
    {
        var allocations = await db.LotAllocations.Where(a => a.OrderId == order.Id).ToListAsync(ct);
        var externals = lines.Where(l => l.VariantExternalId is not null).Select(l => l.VariantExternalId!.Value).Distinct().ToList();
        var variants = externals.Count == 0
            ? new Dictionary<long, Guid>()
            : await db.ProductVariants.Where(v => externals.Contains(v.ExternalId)).ToDictionaryAsync(v => v.ExternalId, v => v.Id, ct);
        var heldLots = allocations.Select(a => a.LotId).Distinct().ToList();
        var variantIds = variants.Values.ToList();
        var lots = await db.Lots
            .Where(l => heldLots.Contains(l.Id) || (variantIds.Contains(l.VariantId) && l.Status == LotStatus.Active))
            .ToListAsync(ct);
        if (lots.Count == 0 && allocations.Count == 0) return null;   // nothing these products came from is recorded

        var byId = lots.ToDictionary(l => l.Id);
        var totals = new Dictionary<Guid, int>();
        foreach (var a in allocations) totals[a.LotId] = totals.GetValueOrDefault(a.LotId) + a.Quantity;
        var now = clock.GetUtcNow().UtcDateTime;
        var placed = DateOnly.FromDateTime(order.PlacedAt);
        var missing = 0;
        var tick = 0;   // allocations made together keep their order, so the newest is given back first

        foreach (var line in lines.Concat(gone))
        {
            var target = order.CancelledAt is not null || gone.Contains(line) ? 0 : line.Left;
            var mine = allocations.Where(a => a.OrderLineId == line.Id).ToList();
            var held = mine.Sum(a => a.Quantity);
            if (held > target)
            {
                foreach (var (id, quantity) in LotRules.Trim(mine.Select(a => new HeldUnits(a.Id, a.Quantity, a.AllocatedAt)), held - target))
                {
                    var a = mine.First(x => x.Id == id);
                    var back = a.Quantity - quantity;
                    if (byId.TryGetValue(a.LotId, out var lot)) lot.Allocated = Math.Max(0, lot.Allocated - back);
                    totals[a.LotId] -= back;
                    if (quantity == 0) db.LotAllocations.Remove(a);
                    else a.Quantity = quantity;
                }
            }
            else if (held < target && line.VariantExternalId is { } ext && variants.TryGetValue(ext, out var variantId)
                     && lots.Any(l => l.VariantId == variantId))
            {
                var stock = lots.Where(l => l.VariantId == variantId && l.Status == LotStatus.Active)
                    .Select(l => new LotStock(l.Id, l.Remaining, l.BestBefore, l.ReceivedOn));
                var plan = LotRules.Plan(stock, target - held, placed);
                foreach (var (lotId, quantity) in plan)
                {
                    byId[lotId].Allocated += quantity;
                    totals[lotId] = totals.GetValueOrDefault(lotId) + quantity;
                    var same = mine.FirstOrDefault(a => a.LotId == lotId);
                    if (same is not null) same.Quantity += quantity;
                    else db.LotAllocations.Add(new LotAllocation
                    {
                        LotId = lotId, OrderId = order.Id, OrderLineId = line.Id, Quantity = quantity, AllocatedAt = now.AddTicks(10 * tick++),
                    });
                }
                missing += target - held - plan.Sum(p => p.Quantity);
            }
        }

        var parts = totals.Where(t => t.Value > 0 && byId.ContainsKey(t.Key))
            .Select(t => $"{byId[t.Key].Code} x{t.Value}").OrderBy(s => s, StringComparer.Ordinal).ToList();
        var note = parts.Count > 0 ? $"lots {string.Join(", ", parts)}" : "no lot units held";
        return missing > 0 ? $"{note}; {missing} not from a recorded lot" : note;
    }
}

public sealed record ReceiveLot(Guid? VariantId, string? Code, string? Supplier, string? SupplierRef, DateOnly? ReceivedOn,
    DateOnly? BestBefore, int? Quantity, string? Notes, bool AddToStock);
public sealed record LotRow(Guid Id, string Code, Guid VariantId, Guid ProductId, string Product, string Variant, string? Sku, string Supplier,
    string? SupplierRef, DateOnly ReceivedOn, DateOnly? BestBefore, int Received, int Allocated, int Remaining, string State, int Orders,
    int Customers, DateTime? RecalledAt, string? RecallReason, string? RecalledBy, string? Notes, bool Sample);
public sealed record LotTraceRow(Guid OrderId, string Order, DateTime PlacedAt, bool Cancelled, int Quantity, Guid? ContactId, string? Customer,
    string? Email, string? Phone);
public sealed record NoticeRow(Guid ContactId, string? Customer, string Channel, string Verdict, string Reason, DateTime At, string By);
public sealed record LotDetail(LotRow Lot, IReadOnlyList<LotTraceRow> Trace, IReadOnlyList<NoticeRow> Notices, string DefaultSubject,
    string DefaultMessage);
public sealed record NotifyResult(int Queued, int Deferred, int Blocked, int AlreadyNotified, int NoContact, IReadOnlyList<NoticeRow> Notices);

/// A request GrowthDesk refuses, with the HTTP status and words to show.
public sealed class LotProblem(int status, string message, string? field = null) : Exception(message)
{
    public int Status { get; } = status;
    public string? Field { get; } = field;
}

/// Day 19: receiving lots (optionally adding them to the store's stock through the Admin API), sample lots, the trace from
/// a lot to its orders and customers, the recall, and the recall message to each customer through the send check.
public sealed class LotService(CrmDb db, WorkspaceAccess access, ConsentService consent, InboxService inbox, OutboxSignal outbox,
    ITeamAlerts alerts, IShopifyAdmin admin, IAuditLog audit, IConfiguration config, TimeProvider clock, ILogger<LotService> log)
{
    public async Task<List<LotRow>> ListAsync(Guid? variantId, CancellationToken ct)
    {
        var q = db.Lots.AsNoTracking();
        if (variantId is { } v) q = q.Where(l => l.VariantId == v);
        var lots = await q.OrderByDescending(l => l.ReceivedOn).ThenBy(l => l.Code).Take(500).ToListAsync(ct);
        return await RowsAsync(lots, ct);
    }

    public async Task<LotDetail> DetailAsync(Guid id, CancellationToken ct)
    {
        var lot = await db.Lots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new LotProblem(404, "Lot not found.");
        var row = (await RowsAsync([lot], ct)).Single();
        var trace = await (from a in db.LotAllocations.AsNoTracking()
                           join o in db.Orders.AsNoTracking() on a.OrderId equals o.Id
                           where a.LotId == id
                           select new { o.Id, o.Name, o.PlacedAt, o.CancelledAt, a.Quantity, o.ContactId, o.Email }).ToListAsync(ct);
        var contactIds = trace.Where(t => t.ContactId is not null).Select(t => t.ContactId!.Value).Distinct().ToList();
        var contacts = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var rows = trace.GroupBy(t => t.Id).Select(g =>
        {
            var t = g.First();
            var c = t.ContactId is { } cid && contacts.TryGetValue(cid, out var found) ? found : null;
            return new LotTraceRow(t.Id, t.Name, t.PlacedAt, t.CancelledAt is not null, g.Sum(x => x.Quantity), c?.Id,
                c is null ? null : Name(c), c?.Email ?? t.Email, c?.Phone);
        }).OrderByDescending(r => r.PlacedAt).ToList();
        return new LotDetail(row, rows, await NoticesAsync(id, contacts, ct), LotRules.DefaultSubject, LotRules.DefaultMessage);
    }

    public async Task<LotRow> ReceiveAsync(ReceiveLot req, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var variant = req.VariantId is { } vid ? await db.ProductVariants.FirstOrDefaultAsync(v => v.Id == vid, ct) : null;
        if (variant is null) throw new LotProblem(400, "Choose the product and variant the lot is of.", "variantId");
        var product = await db.Products.AsNoTracking().FirstAsync(p => p.Id == variant.ProductId, ct);
        var receivedOn = req.ReceivedOn ?? today;
        if (LotRules.Problem(req.Quantity, receivedOn, req.BestBefore, today) is { } problem) throw new LotProblem(400, problem, "quantity");
        var supplier = req.Supplier?.Trim() ?? "";
        if (supplier.Length is 0 or > 120) throw new LotProblem(400, "Supplier: who the lot came from (up to 120 characters).", "supplier");
        var quantity = req.Quantity!.Value;

        var codes = (await db.Lots.AsNoTracking().Select(l => l.Code).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        string code;
        if (!string.IsNullOrWhiteSpace(req.Code))
        {
            code = LotRules.CleanCode(req.Code) ?? throw new LotProblem(400, "Lot number: letters, digits and - _ . / only.", "code");
            if (codes.Contains(code)) throw new LotProblem(409, $"Lot {code} is recorded already.");
        }
        else code = LotRules.DefaultCode(variant.Sku, receivedOn, codes.Contains);

        if (req.AddToStock) await AddToStoreStockAsync(variant, product, quantity, code, now, ct);

        var lot = new Lot
        {
            Code = code, VariantId = variant.Id, Supplier = supplier, SupplierRef = Cut(req.SupplierRef, 80), ReceivedOn = receivedOn,
            BestBefore = req.BestBefore, Received = quantity, Notes = Cut(req.Notes, 500), CreatedAt = now,
        };
        db.Lots.Add(lot);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Lot", code, $"{access.AuditTag} {quantity} of {product.Title} {variant.Title}{(req.AddToStock ? ", added to store stock" : "")}");
        return (await RowsAsync([lot], ct)).Single();
    }

    /// The store's available stock goes up by the lot, guarded the Day 18 way (only if the store still has the level shown).
    private async Task AddToStoreStockAsync(ProductVariant variant, Product product, int quantity, string code, DateTime now, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        if (CommerceSamples.IsSampleProduct(product.ExternalId))
            throw new LotProblem(409, "Sample products aren't in the store: record the lot without adding it to the store's stock.");
        if (ws.ShopDomain.Length == 0 || !admin.Configured(ws.Slug))
            throw new LotProblem(409, "The store's Admin API isn't set up, so the lot can't be added to its stock. Record it without that.");
        if (variant.InventoryItemId is null || ws.ShopLocationId is null)
            throw new LotProblem(409, "GrowthDesk doesn't know this item's inventory or the store's location yet: press Sync first.");
        var before = variant.InventoryQuantity ?? 0;
        var after = before + quantity;
        if (after > CommerceRules.MaxStock) throw new LotProblem(400, "That would take the store's stock past 1,000,000.", "quantity");
        StockSetResult result;
        try
        {
            result = await admin.SetStockAsync(ws.Slug, ws.ShopDomain, new StockChange(variant.InventoryItemId.Value, ws.ShopLocationId.Value, after,
                ws.ShopLocations <= 1 ? variant.InventoryQuantity : null, Guid.NewGuid().ToString(), $"growthdesk://lot/{code}"), ct);
        }
        catch (ShopifyAdminException ex) { throw new LotProblem(502, ex.Message); }
        if (result.Outcome == StockSetOutcome.Stale) throw new LotProblem(409, result.Message);
        if (result.Outcome == StockSetOutcome.Refused) throw new LotProblem(400, result.Message, "quantity");
        variant.InventoryQuantity = after;
        variant.InventoryUpdatedAt = now;
    }

    /// Two lots for each variant of the sample catalogue: an older one that expires sooner and a fresh one, so sample
    /// orders show first-expiry-first. Pressing it again the same day adds nothing.
    public async Task<int> SamplesAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var products = (await db.Products.AsNoTracking().Include(p => p.Variants).Where(p => p.DeletedAt == null).ToListAsync(ct))
            .Where(p => CommerceSamples.IsSampleProduct(p.ExternalId)).ToList();
        if (products.Count == 0) throw new LotProblem(409, "Send the sample catalogue first: sample lots are for its products.");
        var codes = (await db.Lots.AsNoTracking().Select(l => l.Code).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var made = 0;
        foreach (var v in products.SelectMany(p => p.Variants))
        {
            foreach (var (daysAgo, shelfDays, quantity, batch) in new[] { (30, 45, 12, "A"), (3, 200, 120, "B") })
            {
                var received = today.AddDays(-daysAgo);
                var code = $"{LotRules.CleanCode(v.Sku) ?? "LOT"}-{received:yyMMdd}";
                if (!codes.Add(code)) continue;
                db.Lots.Add(new Lot
                {
                    Code = code, VariantId = v.Id, Supplier = "Coastal Pet Foods Ltd", SupplierRef = $"CPF-{received:yyMMdd}-{batch}",
                    ReceivedOn = received, BestBefore = received.AddDays(shelfDays), Received = quantity, Sample = true, CreatedAt = now,
                });
                made++;
            }
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Sample", "Lot", "samples", $"{access.AuditTag} {made} lots");
        return made;
    }

    public async Task<LotDetail> RecallAsync(Guid id, string? reason, string by, CancellationToken ct)
    {
        var why = reason?.Trim() ?? "";
        if (why.Length is < 3 or > 300) throw new LotProblem(400, "Reason: why the lot is recalled (3 to 300 characters).", "reason");
        var lot = await db.Lots.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new LotProblem(404, "Lot not found.");
        if (lot.Status == LotStatus.Recalled) throw new LotProblem(409, $"Lot {lot.Code} is recalled already.");
        lot.Status = LotStatus.Recalled;
        lot.RecalledAt = clock.GetUtcNow().UtcDateTime;
        lot.RecallReason = why;
        lot.RecalledBy = Cut(by, 120);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Recall", "Lot", lot.Code, $"{access.AuditTag} {why}");

        var detail = await DetailAsync(id, ct);
        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        var customers = detail.Trace.Where(t => !t.Cancelled).Select(t => t.ContactId ?? t.OrderId).Distinct().Count();
        var result = await alerts.SendAsync(
            $"Recall: lot {lot.Code} ({detail.Lot.Product}, {detail.Lot.Variant}). {why}\n" +
            $"{detail.Lot.Allocated} sold in {detail.Trace.Count} orders to {customers} customers; {detail.Lot.Remaining} left in stock.\n{appBase}/commerce", ct);
        log.LogInformation("Recall alert for lot {Lot}: {Result}", lot.Code, result);
        return detail;
    }

    /// The recall message to each customer who received the lot, through the send check (consent, address, texting
    /// hours), one per customer per channel: a customer already queued or waiting on that channel is not sent it again.
    public async Task<NotifyResult> NotifyAsync(Guid id, string? channelName, string? subject, string? message, string by, CancellationToken ct)
    {
        if (!Enum.TryParse<ConsentChannel>(channelName, true, out var channel) || channel is not (ConsentChannel.Email or ConsentChannel.Sms))
            throw new LotProblem(400, "Channel: Email or Sms.", "channel");
        var template = string.IsNullOrWhiteSpace(message) ? LotRules.DefaultMessage : message.Trim();
        if (template.Length > LotRules.MaxMessage) throw new LotProblem(400, $"Message: at most {LotRules.MaxMessage} characters.", "message");
        var subjectTemplate = string.IsNullOrWhiteSpace(subject) ? LotRules.DefaultSubject : subject.Trim();
        if (subjectTemplate.Length > 150) throw new LotProblem(400, "Subject: at most 150 characters.", "subject");

        var detail = await DetailAsync(id, ct);
        if (detail.Lot.State != "Recalled") throw new LotProblem(409, "Recall the lot first: the message goes to the customers of a recalled lot.");
        var now = clock.GetUtcNow().UtcDateTime;
        var orders = detail.Trace.Where(t => !t.Cancelled).ToList();
        var noContact = orders.Count(t => t.ContactId is null);
        var done = await db.RecallNotices.AsNoTracking()
            .Where(n => n.LotId == id && n.Channel == channel && (n.Verdict == "Allowed" || n.Verdict == "Deferred"))
            .Select(n => n.ContactId).ToListAsync(ct);
        var already = 0;
        var product = $"{detail.Lot.Product}{(detail.Lot.Variant is "" or "Default Title" ? "" : $" ({detail.Lot.Variant})")}";
        var made = new List<RecallNotice>();
        foreach (var group in orders.Where(t => t.ContactId is not null).GroupBy(t => t.ContactId!.Value))
        {
            if (done.Contains(group.Key)) { already++; continue; }
            var contact = await db.Contacts.FirstAsync(c => c.Id == group.Key, ct);
            var orderNames = string.Join(", ", group.OrderBy(t => t.PlacedAt).Select(t => t.Order));
            var body = LotRules.Render(template, contact.FirstName, product, detail.Lot.Code, orderNames, detail.Lot.BestBefore);
            var (check, _, _) = await consent.CheckNowAsync(contact, channel, now, ct);
            var outbound = InboxService.NewOutbound(contact, channel, body,
                channel == ConsentChannel.Email ? LotRules.Render(subjectTemplate, contact.FirstName, product, detail.Lot.Code, orderNames, null) : null,
                by, check, now);
            db.Outbound.Add(outbound);
            await inbox.AttachAsync(outbound, contact, ct);
            var notice = new RecallNotice
            {
                LotId = id, ContactId = contact.Id, Channel = channel, OutboundId = outbound.Id, Verdict = check.Verdict.ToString(),
                Reason = Cut(check.Reason, 200) ?? "", At = now, By = Cut(by, 120) ?? "",
            };
            db.RecallNotices.Add(notice);
            made.Add(notice);
        }
        await db.SaveChangesAsync(ct);
        if (made.Any(n => n.Verdict == nameof(SendVerdict.Allowed))) outbox.Wake();
        var contactIds = orders.Where(t => t.ContactId is not null).Select(t => t.ContactId!.Value).Distinct().ToList();
        var contacts = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var notices = await NoticesAsync(id, contacts, ct);
        await audit.WriteAsync("Notify", "Lot", detail.Lot.Code, $"{access.AuditTag} {channel}: {made.Count} through the send check, {already} already notified");
        return new NotifyResult(made.Count(n => n.Verdict == nameof(SendVerdict.Allowed)), made.Count(n => n.Verdict == nameof(SendVerdict.Deferred)),
            made.Count(n => n.Verdict == nameof(SendVerdict.Blocked)), already, noContact, notices);
    }

    // ---- helpers ----

    private async Task<List<NoticeRow>> NoticesAsync(Guid lotId, Dictionary<Guid, Contact> contacts, CancellationToken ct)
    {
        var notices = await db.RecallNotices.AsNoTracking().Where(n => n.LotId == lotId).OrderByDescending(n => n.At).ToListAsync(ct);
        return notices.Select(n => new NoticeRow(n.ContactId, contacts.TryGetValue(n.ContactId, out var c) ? Name(c) : null, n.Channel.ToString(),
            n.Verdict, n.Reason, n.At, n.By)).ToList();
    }

    private async Task<List<LotRow>> RowsAsync(List<Lot> lots, CancellationToken ct)
    {
        var variantIds = lots.Select(l => l.VariantId).Distinct().ToList();
        var variants = await db.ProductVariants.AsNoTracking().Where(v => variantIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var productIds = variants.Values.Select(v => v.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var lotIds = lots.Select(l => l.Id).ToList();
        var reach = await (from a in db.LotAllocations.AsNoTracking()
                           join o in db.Orders.AsNoTracking() on a.OrderId equals o.Id
                           where lotIds.Contains(a.LotId)
                           select new { a.LotId, a.OrderId, o.ContactId }).ToListAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return lots.Select(l =>
        {
            var v = variants.GetValueOrDefault(l.VariantId);
            var p = v is null ? null : products.GetValueOrDefault(v.ProductId);
            var mine = reach.Where(r => r.LotId == l.Id).ToList();
            return new LotRow(l.Id, l.Code, l.VariantId, p?.Id ?? Guid.Empty, p?.Title ?? "Removed product", v?.Title ?? "", v?.Sku, l.Supplier,
                l.SupplierRef, l.ReceivedOn, l.BestBefore, l.Received, l.Allocated, l.Remaining,
                LotRules.State(l.Status, l.Remaining, l.BestBefore, today), mine.Select(r => r.OrderId).Distinct().Count(),
                mine.Where(r => r.ContactId is not null).Select(r => r.ContactId).Distinct().Count(), l.RecalledAt, l.RecallReason, l.RecalledBy,
                l.Notes, l.Sample);
        }).ToList();
    }

    private static string Name(Contact c) => $"{c.FirstName} {c.LastName}".Trim();

    private static string? Cut(string? text, int max) =>
        string.IsNullOrWhiteSpace(text) ? null : CommerceRules.Cut(text.Trim(), max);
}
