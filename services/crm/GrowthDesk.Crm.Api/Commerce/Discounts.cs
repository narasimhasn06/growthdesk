using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 21: one suggestion for the page. Running: approved and not yet past EndsAt. Orders, Sales and Given: the orders that used
/// the code since it started, what they came to after refunds, and the discount they got.
public sealed record SuggestionRow(Guid Id, Guid ProductId, string ProductTitle, string Kind, int Percent, int Days, int MaxDays, string Code,
    string Reason, string Pitch, int Stock, int Sold30, int SoldPrev30, int ExpiringUnits, DateOnly? BestBefore, int RulePercent, string By,
    string? Model, string? Note, decimal? CostUsd, string Status, bool Running, DateTime CreatedAt, DateTime? ReviewedAt, string? ReviewedBy,
    string? ReviewNote, DateTime? StartsAt, DateTime? EndsAt, string? ShopifyDiscountId, bool Sample, int Orders, decimal Sales, decimal Given,
    string Currency);

/// Day 21: what a run did. Looked: products looked at; Made: new suggestions; Lines: what happened to the others, in words.
public sealed record FindResult(int Looked, int Made, IReadOnlyList<string> Lines, string Summary);

/// Day 21: a manager may change the figures before approving. Each is optional; left out, the suggestion's own is kept.
public sealed record DiscountApproveBody(int? Percent, int? Days, string? Code);
public sealed record DiscountRejectBody(string? Note);
public sealed record ApproveResult(SuggestionRow Suggestion, string Message);

/// Day 21: AI discount suggestions. Finds products worth a code (DiscountRules), has DiscountWriter word them, keeps them for a
/// manager, and on approval creates the code in Shopify through the Admin API (or marks it to be created by hand).
public sealed class DiscountService(CrmDb db, WorkspaceAccess access, DiscountWriter writer, IShopifyAdmin admin, IAuditLog audit,
    IConfiguration config, TimeProvider clock, ILogger<DiscountService> log)
{
    private int MaxPercent => Math.Clamp(config.GetValue("Discounts:MaxPercent", DiscountRules.DefaultMaxPercent), DiscountRules.MinPercent, 90);

    // ---- reading ----

    public async Task<List<SuggestionRow>> ListAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var list = await db.DiscountSuggestions.AsNoTracking().OrderByDescending(s => s.CreatedAt).Take(200).ToListAsync(ct);
        var started = list.Where(s => s.StartsAt is not null).Select(s => s.StartsAt!.Value).DefaultIfEmpty(now).Min();
        var orders = list.Any(s => s.StartsAt is not null)
            ? await db.Orders.AsNoTracking().Where(o => o.PlacedAt >= started && o.CancelledAt == null)
                .Select(o => new { o.DiscountCodes, Goods = o.Subtotal - (o.RefundedGoods ?? (o.Refunded < o.Subtotal ? o.Refunded : o.Subtotal)), o.Discounts, o.PlacedAt, o.Currency }).ToListAsync(ct)
            : [];
        var currency = StoreCurrency(ws);
        return list.Select(s =>
        {
            var used = s.StartsAt is null ? [] : orders.Where(o => o.PlacedAt >= s.StartsAt
                && o.DiscountCodes.Any(c => string.Equals(c, s.Code, StringComparison.OrdinalIgnoreCase))).ToList();
            return new SuggestionRow(s.Id, s.ProductId, s.ProductTitle, s.Kind.ToString(), s.Percent, s.Days, s.MaxDays, s.Code, s.Reason, s.Pitch,
                s.Stock, s.Sold30, s.SoldPrev30, s.ExpiringUnits, s.BestBefore, s.RulePercent, s.By, s.Model, s.Note, s.AiCostUsd,
                s.Status.ToString(), s.Status is SuggestionStatus.Live or SuggestionStatus.Manual && s.EndsAt > now, s.CreatedAt, s.ReviewedAt,
                s.ReviewedBy, s.ReviewNote, s.StartsAt, s.EndsAt, s.ShopifyDiscountId, s.Sample, used.Count,
                used.Sum(o => Math.Max(0m, o.Goods)), used.Sum(o => o.Discounts), used.FirstOrDefault()?.Currency ?? currency);
        }).ToList();
    }

    // ---- finding ----

    /// Looks at every active product and makes up to DiscountRules.MaxPerRun new suggestions, most stock at risk first. A product
    /// that already has one waiting or running, or had one rejected in the last DiscountRules.RestDays days, is left alone.
    public async Task<FindResult> FindAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = Today(ws);
        var signals = await SignalsAsync(today, now, ct);
        var result = await MakeAsync(ws, signals, today, now, sample: false, ct);
        await audit.WriteAsync("Find", "DiscountSuggestion", "run", $"{access.AuditTag} {result.Summary}");
        return result;
    }

    /// The sample catalogue's four products with made-up sales and lots: Salmon Crunch Bites has a batch close to its best-before
    /// date, Peanut Butter Pup Cookies far more stock than it sells, Chicken Jerky Strips halved sales, and Calming Chamomile Chews
    /// is low on stock, so it gets none. The catalogue is added first when it isn't there. Their codes never go to Shopify.
    public async Task<FindResult> SamplesAsync(CommerceInbox inbox, CommerceProcessor processor, CancellationToken ct)
    {
        var ws = await Ws(ct);
        if (ws.ShopDomain.Length == 0) throw new LotProblem(409, "Connect a Shopify store first: samples come from the connected store.");
        var now = clock.GetUtcNow().UtcDateTime;
        var today = Today(ws);
        var ids = SampleSignals.Keys.ToList();
        var products = await db.Products.AsNoTracking().Include(p => p.Variants).Where(p => ids.Contains(p.ExternalId) && p.DeletedAt == null).ToListAsync(ct);
        if (products.Count < ids.Count)
        {
            foreach (var (_, d) in CommerceSamples.Build("catalog", ws.ShopDomain, now, Random.Shared, StoreCurrency(ws)))
                await inbox.ReceiveAsync(d, ct);
            await processor.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct, ws.Id);
            products = await db.Products.AsNoTracking().Include(p => p.Variants).Where(p => ids.Contains(p.ExternalId) && p.DeletedAt == null).ToListAsync(ct);
        }
        var signals = products.Select(p =>
        {
            var (sold, prev, expiring, days) = SampleSignals[p.ExternalId];
            var stock = p.Variants.Sum(v => v.InventoryQuantity ?? 0);
            return new ProductSignal(p.Id, p.ExternalId, p.Title, p.Variants.Select(v => v.Price).DefaultIfEmpty(0).Min(), stock, sold, prev,
                Math.Min(expiring, stock), expiring > 0 ? today.AddDays(days) : null);
        }).ToList();
        var result = await MakeAsync(ws, signals, today, now, sample: true, ct);
        await audit.WriteAsync("Sample", "DiscountSuggestion", "samples", $"{access.AuditTag} {result.Summary}");
        return result;
    }

    /// Sold in the last 30 days, sold in the 30 before, units close to best-before, and in how many days.
    private static readonly Dictionary<long, (int Sold30, int Prev30, int Expiring, int InDays)> SampleSignals = new()
    {
        [9100000001] = (18, 20, 60, 12),     // Salmon Crunch Bites: a batch of 60 near its date, about 7 will sell by then
        [9100000002] = (4, 6, 0, 0),         // Peanut Butter Pup Cookies: 220 in stock, 4 sold
        [9100000003] = (12, 30, 0, 0),       // Chicken Jerky Strips: 30 sold, then 12, with 35 in stock
        [9100000004] = (3, 4, 0, 0),         // Calming Chamomile Chews: 8 in stock, low: none
    };

    private async Task<FindResult> MakeAsync(Workspace ws, List<ProductSignal> signals, DateOnly today, DateTime now, bool sample, CancellationToken ct)
    {
        var rest = now.AddDays(-DiscountRules.RestDays);
        var existing = await db.DiscountSuggestions.AsNoTracking()
            .Select(s => new { s.ProductId, s.Status, s.EndsAt, s.ReviewedAt, s.Code }).ToListAsync(ct);
        var busy = existing.Where(s => s.Status == SuggestionStatus.Pending
                || s.Status is SuggestionStatus.Live or SuggestionStatus.Manual && s.EndsAt > now
                || s.Status == SuggestionStatus.Rejected && s.ReviewedAt > rest)
            .GroupBy(s => s.ProductId).ToDictionary(g => g.Key, g => g.First().Status);
        var taken = new HashSet<string>(existing.Select(s => s.Code), StringComparer.OrdinalIgnoreCase);
        foreach (var code in await db.SalesReps.AsNoTracking().Select(r => r.Code).ToListAsync(ct)) taken.Add(code);

        var lines = new List<string>();
        var found = new List<(ProductSignal Signal, DiscountCandidate Candidate)>();
        foreach (var s in signals.OrderBy(s => s.Title))
        {
            var c = DiscountRules.Suggest(s, today, ws.LowStockAt, MaxPercent);
            if (c is null)
            {
                if (sample) lines.Add(s.Stock <= ws.LowStockAt ? $"{s.Title}: low on stock ({s.Stock}), so no discount." : $"{s.Title}: nothing to suggest.");
                continue;
            }
            if (busy.TryGetValue(s.ProductId, out var status))
            {
                lines.Add(status == SuggestionStatus.Rejected
                    ? $"{s.Title}: a suggestion was turned down in the last {DiscountRules.RestDays} days."
                    : $"{s.Title}: already has a suggestion {(status == SuggestionStatus.Pending ? "waiting" : "running")}.");
                continue;
            }
            found.Add((s, c));
        }
        // the most stock at risk first: expiring, then overstock, then slowing; within a kind, by the value of the stock
        var chosen = found.OrderBy(f => f.Candidate.Kind)
            .ThenByDescending(f => (f.Candidate.Kind == SuggestionKind.Expiring ? f.Signal.ExpiringUnits : f.Signal.Stock) * f.Signal.Price)
            .Take(DiscountRules.MaxPerRun).ToList();
        var chosenIds = chosen.Select(f => f.Signal.ProductId).ToHashSet();
        foreach (var f in found.Where(f => !chosenIds.Contains(f.Signal.ProductId)))
            lines.Add($"{f.Signal.Title}: left for the next run ({DiscountRules.MaxPerRun} at a time).");

        var currency = StoreCurrency(ws);
        var made = 0;
        foreach (var (s, c) in chosen)
        {
            var code = DiscountRules.UniqueCode(DiscountRules.Code(c.Kind, s.Title), taken);
            taken.Add(code);
            var draft = await writer.WriteAsync(new DiscountFacts(ws.Name, ws.Industry, ws.AiTone, currency, s, c, code, MaxPercent), ct);
            db.DiscountSuggestions.Add(new DiscountSuggestion
            {
                ProductId = s.ProductId, ProductExternalId = s.ExternalId, ProductTitle = CommerceRules.Cut(s.Title, 255), Kind = c.Kind,
                Percent = draft.Percent, Days = draft.Days, MaxDays = c.MaxDays, Code = code, Reason = draft.Reason, Pitch = draft.Pitch,
                Stock = s.Stock, Sold30 = s.Sold30, SoldPrev30 = s.SoldPrev30, ExpiringUnits = s.ExpiringUnits, BestBefore = s.BestBefore,
                RulePercent = c.Percent, By = draft.By, Model = draft.Model, Note = draft.Note,
                AiInputTokens = draft.By == "ai" || draft.InputTokens > 0 ? draft.InputTokens : null,
                AiOutputTokens = draft.By == "ai" || draft.OutputTokens > 0 ? draft.OutputTokens : null,
                AiCostUsd = draft.CostUsd, Status = SuggestionStatus.Pending, CreatedAt = now, Sample = sample,
            });
            lines.Insert(made, $"{s.Title}: {draft.Percent}% off for {draft.Days} days ({c.Kind.ToString().ToLowerInvariant()}), code {code}.");
            made++;
        }
        await db.SaveChangesAsync(ct);
        var summary = made == 0
            ? $"{signals.Count} {(signals.Count == 1 ? "product" : "products")} looked at; nothing new to suggest."
            : $"{signals.Count} {(signals.Count == 1 ? "product" : "products")} looked at; {made} {(made == 1 ? "suggestion" : "suggestions")} waiting for approval.";
        log.LogInformation("Discount suggestions for {Workspace}: {Summary}", ws.Slug, summary);
        return new FindResult(signals.Count, made, lines, summary);
    }

    /// Every active product with tracked stock: its stock, its sales in the last 30 days and the 30 before (cancelled orders left
    /// out, refunds taken off), and its units in active lots whose best-before date falls within DiscountRules.ExpiryWindowDays.
    private async Task<List<ProductSignal>> SignalsAsync(DateOnly today, DateTime now, CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().Include(p => p.Variants)
            .Where(p => p.DeletedAt == null && p.Status == "active").ToListAsync(ct);
        var since = now.AddDays(-60);
        var sold = await (from l in db.OrderLines.AsNoTracking()
                          join o in db.Orders.AsNoTracking() on l.OrderId equals o.Id
                          where o.CancelledAt == null && o.PlacedAt >= since && l.ProductExternalId != null
                          select new { Product = l.ProductExternalId!.Value, Qty = l.CurrentQuantity ?? l.Quantity, o.PlacedAt }).ToListAsync(ct);
        var cut = now.AddDays(-30);
        var until = today.AddDays(DiscountRules.ExpiryWindowDays);
        var lots = await db.Lots.AsNoTracking()
            .Where(l => l.Status == LotStatus.Active && l.BestBefore != null && l.BestBefore >= today && l.BestBefore <= until && l.Received > l.Allocated)
            .Select(l => new { l.VariantId, Left = l.Received - l.Allocated, BestBefore = l.BestBefore!.Value }).ToListAsync(ct);

        return products.Where(p => p.Variants.Any(v => v.InventoryQuantity is not null)).Select(p =>
        {
            var variantIds = p.Variants.Select(v => v.Id).ToHashSet();
            var mine = lots.Where(l => variantIds.Contains(l.VariantId)).ToList();
            var stock = p.Variants.Sum(v => Math.Max(0, v.InventoryQuantity ?? 0));
            return new ProductSignal(p.Id, p.ExternalId, p.Title, p.Variants.Select(v => v.Price).DefaultIfEmpty(0).Min(), stock,
                sold.Where(x => x.Product == p.ExternalId && x.PlacedAt >= cut).Sum(x => x.Qty),
                sold.Where(x => x.Product == p.ExternalId && x.PlacedAt < cut).Sum(x => x.Qty),
                Math.Min(mine.Sum(l => l.Left), stock), mine.Count > 0 ? mine.Min(l => l.BestBefore) : null);
        }).ToList();
    }

    // ---- approving ----

    public async Task<ApproveResult> ApproveAsync(Guid id, DiscountApproveBody body, string who, CancellationToken ct)
    {
        var ws = await Ws(ct);
        var s = await db.DiscountSuggestions.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new LotProblem(404, "No such suggestion in this workspace.");
        if (s.Status != SuggestionStatus.Pending) throw new LotProblem(409, $"This suggestion is already {s.Status.ToString().ToLowerInvariant()}.");

        var percent = body.Percent ?? s.Percent;
        if (percent < DiscountRules.MinPercent || percent > MaxPercent)
            throw new LotProblem(400, $"Percent: {DiscountRules.MinPercent} to {MaxPercent}.", "percent");
        var days = body.Days ?? s.Days;
        if (days < 1 || days > s.MaxDays)
            throw new LotProblem(400, s.Kind == SuggestionKind.Expiring
                ? $"Days: 1 to {s.MaxDays}, so the code ends before the best-before date."
                : $"Days: 1 to {s.MaxDays}.", "days");
        var code = s.Code;
        if (body.Code is not null && !string.Equals(body.Code.Trim(), s.Code, StringComparison.OrdinalIgnoreCase))
        {
            code = DiscountRules.CleanCode(body.Code) ?? throw new LotProblem(400, "Code: 3 to 30 letters, digits, - or _.", "code");
            if (await db.DiscountSuggestions.AnyAsync(x => x.Id != s.Id && x.Code == code, ct) || await db.SalesReps.AnyAsync(r => r.Code == code, ct))
                throw new LotProblem(409, $"The code {code} is already used by another suggestion or a rep.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        // whole seconds, as Shopify keeps order times: an order placed in the same second as the approval still counts
        var start = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        var oldCode = s.Code;
        s.Percent = percent;
        s.Days = days;
        s.Code = code;
        if (oldCode != code) s.Pitch = CommerceRules.Cut(s.Pitch.Replace(oldCode, code, StringComparison.OrdinalIgnoreCase), 200);
        s.StartsAt = start;
        s.EndsAt = start.AddDays(days);
        s.ReviewedAt = now;
        s.ReviewedBy = CommerceRules.Cut(who, 120);

        string message;
        if (s.Sample)
        {
            s.Status = SuggestionStatus.Manual;
            s.ReviewNote = "Sample: not sent to Shopify.";
            message = "Approved. It's a sample, so nothing was sent to Shopify.";
        }
        else if (ws.ShopDomain.Length == 0 || !admin.Configured(ws.Slug))
        {
            s.Status = SuggestionStatus.Manual;
            s.ReviewNote = "The Admin API isn't connected: create the code in Shopify by hand.";
            message = "Approved. The Admin API isn't connected, so create the code in Shopify by hand with these settings.";
        }
        else
        {
            DiscountResult created;
            try
            {
                created = await admin.CreateDiscountAsync(ws.Slug, ws.ShopDomain,
                    new DiscountRequest(code, DiscountRules.ShopTitle(s.Kind, s.ProductTitle, percent), percent, s.ProductExternalId, start, s.EndsAt.Value), ct);
            }
            catch (ShopifyAdminException ex) { throw new LotProblem(502, ex.Message); }
            if (!created.Created) throw new LotProblem(409, created.Message);
            s.Status = SuggestionStatus.Live;
            s.ShopifyDiscountId = CommerceRules.Cut(created.DiscountId, 120);
            s.ReviewNote = null;
            message = $"Approved. {code} is live in Shopify until {s.EndsAt:d MMM}.";
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Approve", "DiscountSuggestion", code, $"{access.AuditTag} {percent}% off {s.ProductTitle} for {days} days: {s.Status}");
        log.LogInformation("Discount {Code} approved in {Workspace} by {Who}: {Status}", code, ws.Slug, who, s.Status);
        return new ApproveResult((await ListAsync(ct)).First(r => r.Id == s.Id), message);
    }

    public async Task<SuggestionRow> RejectAsync(Guid id, string? note, string who, CancellationToken ct)
    {
        var s = await db.DiscountSuggestions.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new LotProblem(404, "No such suggestion in this workspace.");
        if (s.Status != SuggestionStatus.Pending) throw new LotProblem(409, $"This suggestion is already {s.Status.ToString().ToLowerInvariant()}.");
        var now = clock.GetUtcNow().UtcDateTime;
        s.Status = SuggestionStatus.Rejected;
        s.ReviewedAt = now;
        s.ReviewedBy = CommerceRules.Cut(who, 120);
        s.ReviewNote = string.IsNullOrWhiteSpace(note) ? null : CommerceRules.Cut(note.Trim(), 200);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Reject", "DiscountSuggestion", s.Code, $"{access.AuditTag} {s.ProductTitle}{(s.ReviewNote is null ? "" : $": {s.ReviewNote}")}");
        return (await ListAsync(ct)).First(r => r.Id == s.Id);
    }

    private DateOnly Today(Workspace ws) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, ContactZones.FindOrUtc(ws.TimeZone)));

    private Task<Workspace> Ws(CancellationToken ct) => db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

    private static string StoreCurrency(Workspace ws) => ws.ShopCurrency.Length == 3 ? ws.ShopCurrency : ws.Currency;
}

/// Day 21: looks for discount suggestions once a day (Discounts:PollSeconds, default 86400; 0 turns it off) in every workspace with
/// a store. The first look is a full period after start-up, so a restart never runs it, and "Find suggestions now" is always there.
public sealed class DiscountWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<DiscountWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Discounts:PollSeconds", 86400);
        if (seconds <= 0)
        {
            log.LogInformation("Discount worker is off (Discounts:PollSeconds = 0)");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Discount pass failed: {Reason}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        List<Workspace> spaces;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            spaces = await db.Workspaces.AsNoTracking().Where(w => w.ShopDomain != "").ToListAsync(ct);
        }
        foreach (var ws in spaces)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            await scope.ServiceProvider.GetRequiredService<DiscountService>().FindAsync(ct);
        }
    }
}
