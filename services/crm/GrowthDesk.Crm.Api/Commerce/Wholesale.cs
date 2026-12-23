using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 20: keeps an order's commission in line with the order: made when an order credits a rep (the rep's code, or the
/// buyer's wholesale account), re-worked on refunds and edits while Pending, voided on a cancellation. A Paid commission is
/// never changed; a later change to its order is noted on it instead. Called by CommerceHandler inside the delivery's save.
public sealed class CommissionKeeper(CrmDb db, TimeProvider clock)
{
    public async Task<string?> ReconcileAsync(ShopOrder order, CancellationToken ct)
    {
        var existing = await db.Commissions.FirstOrDefaultAsync(c => c.OrderId == order.Id, ct);
        var reps = await db.SalesReps.Where(r => r.Active).Select(r => new RepCode(r.Id, r.Code)).ToListAsync(ct);
        if (reps.Count == 0 && existing is null) return null;
        Guid? accountRep = order.ContactId is { } cid
            ? await db.WholesaleAccounts.Where(a => a.ContactId == cid && a.Active).Select(a => a.RepId).FirstOrDefaultAsync(ct)
            : null;
        var who = WholesaleRules.Attribute(order.DiscountCodes, reps, accountRep);
        var basis = CommerceRules.Goods(order);   // Day 23: goods only, shipping and tax left out
        var now = clock.GetUtcNow().UtcDateTime;
        var cancelled = order.CancelledAt is not null;

        if (existing is null)
        {
            if (who is null || cancelled) return null;
            var rep = await db.SalesReps.FirstAsync(r => r.Id == who.RepId, ct);
            var made = new Commission
            {
                OrderId = order.Id, RepId = rep.Id, Via = who.Via, Percent = rep.CommissionPercent, Basis = basis,
                Amount = WholesaleRules.Amount(basis, rep.CommissionPercent), Currency = order.Currency, Status = CommissionStatus.Pending,
                CreatedAt = now, UpdatedAt = now,
            };
            db.Commissions.Add(made);
            return $"commission {rep.Code} {made.Amount:0.00} {made.Currency} ({who.Via})";
        }

        if (existing.Status == CommissionStatus.Paid)
        {
            var would = cancelled ? 0m : WholesaleRules.Amount(basis, existing.Percent);
            if (would == existing.Amount) return $"commission paid already ({existing.Amount:0.00} {existing.Currency})";
            existing.Note = CommerceRules.Cut($"The order changed after this was paid: it would now earn {would:0.00} {existing.Currency}.", 200);
            existing.UpdatedAt = now;
            return $"commission paid already; the order now earns {would:0.00} {existing.Currency}, noted for the team";
        }

        if (cancelled || who is null)
        {
            if (existing.Status == CommissionStatus.Void) return null;
            existing.Status = CommissionStatus.Void;
            existing.Amount = 0m;
            existing.Note = cancelled ? "The order was cancelled." : "The order no longer credits a rep.";
            existing.UpdatedAt = now;
            return $"commission void ({existing.Note.TrimEnd('.').ToLowerInvariant()})";
        }

        if (existing.RepId != who.RepId || existing.Status == CommissionStatus.Void)
        {
            existing.RepId = who.RepId;
            existing.Percent = (await db.SalesReps.FirstAsync(r => r.Id == who.RepId, ct)).CommissionPercent;
        }
        existing.Status = CommissionStatus.Pending;
        existing.Via = who.Via;
        existing.Basis = basis;
        existing.Amount = WholesaleRules.Amount(basis, existing.Percent);
        existing.Currency = order.Currency;
        existing.Note = null;
        existing.UpdatedAt = now;
        return $"commission {existing.Amount:0.00} {existing.Currency} ({who.Via})";
    }
}

public sealed record RepBody(string? Name, string? Email, string? Code, decimal? CommissionPercent, bool? Active);
public sealed record RepTotal(string Currency, int Orders, decimal Sales, decimal Pending, decimal Paid);
public sealed record RepRow(Guid Id, string Name, string? Email, string Code, decimal CommissionPercent, bool Active, bool Sample, string? Link,
    int Orders, int Accounts, IReadOnlyList<RepTotal> Totals);
public sealed record CommissionRow(Guid Id, Guid OrderId, string Order, DateTime PlacedAt, string? Customer, Guid RepId, string Rep, string RepCode,
    string Via, decimal Percent, decimal Basis, decimal Amount, string Currency, string Status, string? Note, DateTime? PaidAt, string? PaidBy);
public sealed record AccountBody(Guid? ContactId, string? BusinessName, Guid? RepId, int? ReorderEveryDays, string? Terms, string? Notes, bool? Active);
public sealed record AccountRow(Guid Id, Guid ContactId, string? Customer, string? Email, string? Phone, string BusinessName, Guid? RepId,
    string? Rep, string? Terms, string? Notes, bool Active, bool Sample, int Orders, string? LastOrder, DateOnly? LastOrderOn, int? EveryDays,
    bool Learned, DateOnly? DueOn, int? DaysLeft, string State, DateTime? LastAlertedAt, DateTime? LastRemindedAt, string DefaultReminder);
public sealed record CandidateRow(Guid ContactId, string Name, string? Email, int Orders, DateTime LastOrderAt);
public sealed record CheckResult(int Due, int Alerted, string Summary);
public sealed record ReminderResult(string Verdict, string Reason, string Status);
public sealed record WholesaleSampleResult(int Reps, int Accounts, int Orders);

/// Day 20: reps and their commissions, wholesale accounts and their reorders.
public sealed class WholesaleService(CrmDb db, WorkspaceAccess access, ConsentService consent, InboxService inbox, OutboxSignal outbox,
    ITeamAlerts alerts, IAuditLog audit, IConfiguration config, TimeProvider clock, ILogger<WholesaleService> log)
{
    // ---- reps ----

    public async Task<List<RepRow>> RepsAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var reps = await db.SalesReps.AsNoTracking().OrderByDescending(r => r.Active).ThenBy(r => r.Name).ToListAsync(ct);
        var all = await (from c in db.Commissions.AsNoTracking()
                         join o in db.Orders.AsNoTracking() on c.OrderId equals o.Id
                         select new { c.RepId, c.Status, c.Amount, c.Currency, Goods = o.Subtotal - (o.RefundedGoods ?? (o.Refunded < o.Subtotal ? o.Refunded : o.Subtotal)) }).ToListAsync(ct);
        var accounts = await db.WholesaleAccounts.AsNoTracking().Where(a => a.RepId != null && a.Active)
            .GroupBy(a => a.RepId).Select(g => new { RepId = g.Key, N = g.Count() }).ToListAsync(ct);
        return reps.Select(r =>
        {
            var mine = all.Where(c => c.RepId == r.Id && c.Status != CommissionStatus.Void).ToList();
            var totals = mine.GroupBy(c => c.Currency).Select(g => new RepTotal(g.Key, g.Count(), g.Sum(c => Math.Max(0m, c.Goods)),
                    g.Where(c => c.Status == CommissionStatus.Pending).Sum(c => c.Amount), g.Where(c => c.Status == CommissionStatus.Paid).Sum(c => c.Amount)))
                .OrderByDescending(t => t.Currency == StoreCurrency(ws)).ThenBy(t => t.Currency).ToList();
            return new RepRow(r.Id, r.Name, r.Email, r.Code, r.CommissionPercent, r.Active, r.Sample,
                ws.ShopDomain.Length > 0 ? WholesaleRules.StoreLink(ws.ShopDomain, r.Code) : null, mine.Count,
                accounts.FirstOrDefault(a => a.RepId == r.Id)?.N ?? 0, totals);
        }).ToList();
    }

    public async Task<RepRow> SaveRepAsync(Guid? id, RepBody req, CancellationToken ct)
    {
        var name = req.Name?.Trim() ?? "";
        if (name.Length is < 2 or > 80) throw new LotProblem(400, "Name: 2 to 80 characters.", "name");
        var email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim().ToLowerInvariant();
        if (email is not null && (email.Length > 256 || !email.Contains('@'))) throw new LotProblem(400, "Email: an email address, or leave it empty.", "email");
        var code = WholesaleRules.CleanCode(req.Code)
            ?? throw new LotProblem(400, "Code: 3 to 30 letters, digits, - or _, as the discount code in the store.", "code");
        if (!WholesaleRules.PercentValid(req.CommissionPercent))
            throw new LotProblem(400, $"Commission: 0 to {WholesaleRules.MaxPercent} percent, up to two decimals.", "commissionPercent");

        var rep = id is { } rid ? await db.SalesReps.FirstOrDefaultAsync(r => r.Id == rid, ct) ?? throw new LotProblem(404, "Rep not found.") : null;
        if (await db.SalesReps.AnyAsync(r => r.Code == code && (rep == null || r.Id != rep.Id), ct))
            throw new LotProblem(409, $"Code {code} belongs to another rep.");
        if (rep is null)
        {
            rep = new SalesRep { CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.SalesReps.Add(rep);
        }
        var before = rep.CommissionPercent;
        rep.Name = name;
        rep.Email = email;
        rep.Code = code;
        rep.CommissionPercent = req.CommissionPercent!.Value;
        rep.Active = req.Active ?? rep.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(id is null ? "Create" : "Update", "SalesRep", code,
            $"{access.AuditTag} {rep.CommissionPercent}%{(id is not null && before != rep.CommissionPercent ? $" (was {before}%; earlier orders keep their rate)" : "")}{(rep.Active ? "" : ", inactive")}");
        return (await RepsAsync(ct)).Single(r => r.Id == rep.Id);
    }

    public async Task<List<CommissionRow>> CommissionsAsync(Guid? repId, string? status, CancellationToken ct)
    {
        var q = db.Commissions.AsNoTracking();
        if (repId is { } r) q = q.Where(c => c.RepId == r);
        if (Enum.TryParse<CommissionStatus>(status, true, out var st)) q = q.Where(c => c.Status == st);
        var rows = await (from c in q
                          join o in db.Orders.AsNoTracking() on c.OrderId equals o.Id
                          join rep in db.SalesReps.AsNoTracking() on c.RepId equals rep.Id
                          orderby o.PlacedAt descending
                          select new { c, o.Name, o.PlacedAt, o.ContactId, o.Email, Rep = rep.Name, rep.Code }).Take(500).ToListAsync(ct);
        var ids = rows.Where(x => x.ContactId != null).Select(x => x.ContactId!.Value).Distinct().ToList();
        var names = await db.Contacts.AsNoTracking().Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim(), ct);
        return rows.Select(x => new CommissionRow(x.c.Id, x.c.OrderId, x.Name, x.PlacedAt,
            x.ContactId is { } cid && names.TryGetValue(cid, out var n) ? n : x.Email, x.c.RepId, x.Rep, x.Code, x.c.Via, x.c.Percent, x.c.Basis,
            x.c.Amount, x.c.Currency, x.c.Status.ToString(), x.c.Note, x.c.PaidAt, x.c.PaidBy)).ToList();
    }

    /// Marks Pending commissions Paid. Others in the list are left as they are and counted.
    public async Task<(int Paid, int Skipped)> PayAsync(IReadOnlyList<Guid> ids, string by, CancellationToken ct)
    {
        if (ids.Count is 0 or > 500) throw new LotProblem(400, "Choose 1 to 500 commissions.", "ids");
        var found = await db.Commissions.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var pay = found.Where(c => c.Status == CommissionStatus.Pending).ToList();
        foreach (var c in pay)
        {
            c.Status = CommissionStatus.Paid;
            c.PaidAt = now;
            c.PaidBy = CommerceRules.Cut(by, 120);
            c.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
        var sums = string.Join(", ", pay.GroupBy(c => c.Currency).Select(g => $"{g.Sum(c => c.Amount):0.00} {g.Key}"));
        await audit.WriteAsync("Pay", "Commission", $"{pay.Count}", $"{access.AuditTag} {pay.Count} paid{(sums.Length > 0 ? $": {sums}" : "")}");
        return (pay.Count, ids.Count - pay.Count);
    }

    // ---- wholesale accounts ----

    public async Task<List<AccountRow>> AccountsAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var accounts = await db.WholesaleAccounts.AsNoTracking().OrderBy(a => a.BusinessName).ToListAsync(ct);
        return await RowsAsync(ws, accounts, ct);
    }

    public async Task<List<CandidateRow>> CandidatesAsync(CancellationToken ct)
    {
        var taken = await db.WholesaleAccounts.AsNoTracking().Select(a => a.ContactId).ToListAsync(ct);
        var buyers = await db.Orders.AsNoTracking().Where(o => o.ContactId != null && !taken.Contains(o.ContactId!.Value))
            .GroupBy(o => o.ContactId!.Value).Select(g => new { Id = g.Key, N = g.Count(), Last = g.Max(o => o.PlacedAt) })
            .OrderByDescending(g => g.N).ThenByDescending(g => g.Last).Take(200).ToListAsync(ct);   // repeat buyers first
        var ids = buyers.Select(b => b.Id).ToList();
        var contacts = await db.Contacts.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        return buyers.Where(b => contacts.ContainsKey(b.Id))
            .Select(b => new CandidateRow(b.Id, $"{contacts[b.Id].FirstName} {contacts[b.Id].LastName}".Trim(), contacts[b.Id].Email, b.N, b.Last))
            .ToList();
    }

    public async Task<AccountRow> SaveAccountAsync(Guid? id, AccountBody req, CancellationToken ct)
    {
        var ws = await Ws(ct);
        var business = req.BusinessName?.Trim() ?? "";
        if (business.Length is < 2 or > 120) throw new LotProblem(400, "Business name: 2 to 120 characters.", "businessName");
        if (req.ReorderEveryDays is not (null or (>= 1 and <= 365)))
            throw new LotProblem(400, "Reorder every: 1 to 365 days, or leave it empty to learn it from their orders.", "reorderEveryDays");
        if (req.RepId is { } rid && !await db.SalesReps.AnyAsync(r => r.Id == rid, ct)) throw new LotProblem(400, "Rep not found.", "repId");
        var account = id is { } aid
            ? await db.WholesaleAccounts.FirstOrDefaultAsync(a => a.Id == aid, ct) ?? throw new LotProblem(404, "Wholesale account not found.")
            : null;
        if (account is null)
        {
            var contactId = req.ContactId ?? throw new LotProblem(400, "Choose the customer.", "contactId");
            if (!await db.Contacts.AnyAsync(c => c.Id == contactId, ct)) throw new LotProblem(400, "Customer not found.", "contactId");
            if (await db.WholesaleAccounts.AnyAsync(a => a.ContactId == contactId, ct))
                throw new LotProblem(409, "That customer has a wholesale account already.");
            account = new WholesaleAccount { ContactId = contactId, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.WholesaleAccounts.Add(account);
        }
        account.BusinessName = business;
        account.RepId = req.RepId;
        account.ReorderEveryDays = req.ReorderEveryDays;
        account.Terms = string.IsNullOrWhiteSpace(req.Terms) ? null : CommerceRules.Cut(req.Terms.Trim(), 40);
        account.Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : CommerceRules.Cut(req.Notes.Trim(), 500);
        account.Active = req.Active ?? account.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(id is null ? "Create" : "Update", "WholesaleAccount", business,
            $"{access.AuditTag} every {(account.ReorderEveryDays is { } d ? $"{d} days" : "learned")}{(account.Active ? "" : ", inactive")}");
        return (await RowsAsync(ws, [account], ct)).Single();
    }

    /// Finds accounts that are due or overdue and haven't been alerted since they fell due, and tells the team in one alert.
    public async Task<CheckResult> CheckAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var accounts = await db.WholesaleAccounts.Where(a => a.Active).ToListAsync(ct);
        var rows = await RowsAsync(ws, accounts, ct);
        var due = rows.Where(r => r.State is "Due today" or "Overdue").ToList();
        var alert = rows.Where(r => WholesaleRules.NeedsAlert(
            new ReorderStatus(r.LastOrderOn, r.EveryDays, r.Learned, r.DueOn, r.DaysLeft, r.State), r.LastAlertedAt)).ToList();
        if (alert.Count == 0)
            return new CheckResult(due.Count, 0, due.Count == 0 ? "No wholesale account is due." : "The team was told about these already.");

        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        var lines = alert.Select(r =>
            $"• {r.BusinessName} ({r.Customer ?? r.Email ?? "no contact"}): {(r.DaysLeft == 0 ? "due today" : $"{-r.DaysLeft} days late")}, " +
            $"every {r.EveryDays} days{(r.Learned ? " (learned)" : "")}; last order {r.LastOrder}{(r.Rep is null ? "" : $"; rep {r.Rep}")}");
        var text = $"🔁 {ws.Name}: {alert.Count} wholesale {(alert.Count == 1 ? "reorder is" : "reorders are")} due\n{string.Join('\n', lines)}\n{appBase}/commerce";
        var result = await alerts.SendAsync(text, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var a in accounts.Where(a => alert.Any(r => r.Id == a.Id))) a.LastAlertedAt = now;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Reorder alert for {Workspace}: {Count} accounts; {Result}", ws.Slug, alert.Count, result);
        return new CheckResult(due.Count, alert.Count, $"Alert sent for {alert.Count}: {string.Join(", ", alert.Select(r => r.BusinessName))}.");
    }

    /// A reorder reminder to the buyer, through the send check.
    public async Task<ReminderResult> RemindAsync(Guid id, string? channelName, string? message, string by, CancellationToken ct)
    {
        if (!Enum.TryParse<ConsentChannel>(channelName, true, out var channel) || channel is not (ConsentChannel.Email or ConsentChannel.Sms))
            throw new LotProblem(400, "Channel: Email or Sms.", "channel");
        var template = string.IsNullOrWhiteSpace(message) ? WholesaleRules.DefaultReminder : message.Trim();
        if (template.Length > WholesaleRules.MaxMessage) throw new LotProblem(400, $"Message: at most {WholesaleRules.MaxMessage} characters.", "message");
        var ws = await Ws(ct);
        var account = await db.WholesaleAccounts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new LotProblem(404, "Wholesale account not found.");
        var row = (await RowsAsync(ws, [account], ct)).Single();
        if (row.LastOrderOn is null) throw new LotProblem(409, "This account has no orders yet, so there is nothing to reorder.");
        var contact = await db.Contacts.FirstAsync(c => c.Id == account.ContactId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var days = Today(ws).DayNumber - row.LastOrderOn.Value.DayNumber;
        var body = WholesaleRules.Render(template, contact.FirstName, account.BusinessName, days, row.LastOrder ?? "");
        var (check, _, _) = await consent.CheckNowAsync(contact, channel, now, ct);
        var outbound = InboxService.NewOutbound(contact, channel, body,
            channel == ConsentChannel.Email ? CommerceRules.Cut($"Time to reorder? {account.BusinessName}", 150) : null, by, check, now);
        db.Outbound.Add(outbound);
        await inbox.AttachAsync(outbound, contact, ct);
        if (check.Verdict != SendVerdict.Blocked) account.LastRemindedAt = now;
        await db.SaveChangesAsync(ct);
        if (check.Verdict == SendVerdict.Allowed) outbox.Wake();
        await audit.WriteAsync("Remind", "WholesaleAccount", account.BusinessName, $"{access.AuditTag} {channel}: {check.Verdict}");
        var status = check.Verdict switch
        {
            SendVerdict.Allowed => "Queued: it leaves within a minute.",
            SendVerdict.Deferred => $"Deferred: {check.Reason}",
            _ => $"Blocked: {check.Reason}",
        };
        return new ReminderResult(check.Verdict.ToString(), check.Reason, CommerceRules.Cut(status, 200));
    }

    // ---- samples ----

    /// Two reps, two wholesale buyers and their orders, through the same webhook queue as real orders: Harbour Pet Supplies
    /// orders every 14 days and is 2 days late (rep Riya, by account); Paws & Co Grooming reorders every 30 days (rep Dev);
    /// one shop order uses Dev's code. Pressing it again adds only another shop order with Dev's code.
    public async Task<WholesaleSampleResult> SamplesAsync(CommerceInbox inboxQueue, CommerceProcessor processor, CancellationToken ct)
    {
        var ws = await Ws(ct);
        if (ws.ShopDomain.Length == 0) throw new LotProblem(409, "Connect a Shopify store first: samples come from the connected store.");
        var now = clock.GetUtcNow().UtcDateTime;
        var currency = StoreCurrency(ws);
        var riya = await SampleRepAsync("Riya Sharma", "riya.sharma@northpaw.example.com", "RIYA10", 10m, now, ct);
        var dev = await SampleRepAsync("Dev Rao", "dev.rao@northpaw.example.com", "DEV8", 8m, now, ct);
        await db.SaveChangesAsync(ct);

        var rng = Random.Shared;
        var harbour = ("Meera", "Iyer", "meera.iyer@harbourpets.example.com", true);
        var paws = ("Tom", "Becker", "tom.becker@pawsandco.example.com", false);
        // accounts first, so their orders credit the account's rep as they are applied; a buyer's order history is sent only
        // when its account is new, so pressing again never muddles the rhythm learned from it
        var harbourNew = await SampleAccountAsync("Harbour Pet Supplies", harbour, riya.Id, null, "Net 30", now, ct);
        var pawsNew = await SampleAccountAsync("Paws & Co Grooming", paws, dev.Id, 30, "Net 14", now, ct);
        await db.SaveChangesAsync(ct);
        var orders = new List<(string Label, CommerceDelivery Delivery)>();
        if (harbourNew)
            foreach (var daysAgo in new[] { 44, 30, 16 })
                orders.Add(CommerceSamples.SampleOrder(ws.ShopDomain, now.AddDays(-daysAgo), currency, rng, harbour,
                    [("NP-SAL-500", 12), ("NP-PBC-24", 24)], wholesale: true));
        if (pawsNew)
            orders.Add(CommerceSamples.SampleOrder(ws.ShopDomain, now.AddDays(-10), currency, rng, paws, [("NP-CAL-60", 6), ("NP-CHJ-150", 10)],
                wholesale: true));
        orders.Add(CommerceSamples.SampleOrder(ws.ShopDomain, now, currency, rng, code: dev.Code, codePercent: dev.CommissionPercent));
        var made = (harbourNew ? 1 : 0) + (pawsNew ? 1 : 0);
        foreach (var (_, d) in orders) await inboxQueue.ReceiveAsync(d, ct);
        // apply them now, so the page shows them at once: the clock read again, as the deliveries arrived after `now`
        await processor.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct, ws.Id);
        await audit.WriteAsync("Sample", "WholesaleAccount", "samples", $"{access.AuditTag} 2 reps, {made} accounts, {orders.Count} orders");
        return new WholesaleSampleResult(2, made, orders.Count);
    }

    private async Task<SalesRep> SampleRepAsync(string name, string email, string code, decimal percent, DateTime now, CancellationToken ct)
    {
        var rep = await db.SalesReps.FirstOrDefaultAsync(r => r.Code == code, ct);
        if (rep is not null) return rep;
        rep = new SalesRep { Name = name, Email = email, Code = code, CommissionPercent = percent, Sample = true, CreatedAt = now };
        db.SalesReps.Add(rep);
        return rep;
    }

    /// The buyer's contact is made here (as the first order would make it), so the account exists before its orders arrive.
    private async Task<bool> SampleAccountAsync(string business, (string First, string Last, string Email, bool Subscribed) buyer, Guid repId,
        int? every, string terms, DateTime now, CancellationToken ct)
    {
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Email == buyer.Email, ct);
        if (contact is null)
        {
            contact = new Contact
            {
                FirstName = buyer.First, LastName = buyer.Last, Email = buyer.Email, Company = business, Source = "Shopify",
                Tags = ["customer", "wholesale"], CreatedAt = now, UpdatedAt = now,
            };
            db.Contacts.Add(contact);
        }
        if (await db.WholesaleAccounts.AnyAsync(a => a.ContactId == contact.Id, ct)) return false;
        db.WholesaleAccounts.Add(new WholesaleAccount
        {
            ContactId = contact.Id, BusinessName = business, RepId = repId, ReorderEveryDays = every, Terms = terms, Sample = true, CreatedAt = now,
        });
        return true;
    }

    // ---- helpers ----

    private async Task<List<AccountRow>> RowsAsync(Workspace ws, List<WholesaleAccount> accounts, CancellationToken ct)
    {
        var contactIds = accounts.Select(a => a.ContactId).ToList();
        var contacts = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var orders = await db.Orders.AsNoTracking().Where(o => o.ContactId != null && contactIds.Contains(o.ContactId!.Value) && o.CancelledAt == null)
            .Select(o => new { ContactId = o.ContactId!.Value, o.Name, o.PlacedAt }).ToListAsync(ct);
        var repIds = accounts.Where(a => a.RepId != null).Select(a => a.RepId!.Value).Distinct().ToList();
        var reps = await db.SalesReps.AsNoTracking().Where(r => repIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var zone = ContactZones.FindOrUtc(ws.TimeZone);
        var today = Today(ws);
        return accounts.Select(a =>
        {
            var mine = orders.Where(o => o.ContactId == a.ContactId).OrderBy(o => o.PlacedAt).ToList();
            var days = mine.Select(o => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(o.PlacedAt, DateTimeKind.Utc), zone)))
                .ToList();
            var s = WholesaleRules.Reorder(days, a.ReorderEveryDays, today);
            var c = contacts.GetValueOrDefault(a.ContactId);
            return new AccountRow(a.Id, a.ContactId, c is null ? null : $"{c.FirstName} {c.LastName}".Trim(), c?.Email, c?.Phone, a.BusinessName,
                a.RepId, a.RepId is { } r ? reps.GetValueOrDefault(r) : null, a.Terms, a.Notes, a.Active, a.Sample, mine.Count, mine.LastOrDefault()?.Name,
                s.LastOrder, s.EveryDays, s.Learned, s.DueOn, s.DaysLeft, a.Active ? s.State : "Inactive", a.LastAlertedAt, a.LastRemindedAt,
                WholesaleRules.DefaultReminder);
        }).ToList();
    }

    private DateOnly Today(Workspace ws) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, ContactZones.FindOrUtc(ws.TimeZone)));

    private Task<Workspace> Ws(CancellationToken ct) => db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

    private static string StoreCurrency(Workspace ws) => ws.ShopCurrency.Length == 3 ? ws.ShopCurrency : ws.Currency;
}

/// Day 20: checks every Wholesale:PollSeconds (an hour by default) for reorders that fell due, in each workspace with
/// wholesale accounts; 0 switches it off, as the tests do.
public sealed class WholesaleWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<WholesaleWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Wholesale:PollSeconds", 3600);
        if (seconds <= 0)
        {
            log.LogInformation("Wholesale worker is off (Wholesale:PollSeconds = 0)");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        try
        {
            do
            {
                try { await RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Wholesale pass failed: {Reason}", ex.Message);
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        List<Workspace> spaces;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var withAccounts = await db.WholesaleAccounts.IgnoreQueryFilters().Where(a => a.Active).Select(a => a.WorkspaceId).Distinct().ToListAsync(ct);
            spaces = await db.Workspaces.AsNoTracking().Where(w => withAccounts.Contains(w.Id)).ToListAsync(ct);
        }
        foreach (var ws in spaces)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            await scope.ServiceProvider.GetRequiredService<WholesaleService>().CheckAsync(ct);
        }
    }
}
