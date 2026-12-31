using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.WarRoom;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 22: Source says whose webhook it is (Shopify or Razorpay); the duplicate check and the handler go by it.
public sealed record CommerceDelivery(string DeliveryId, string? EventId, string Topic, string Shop, DateTime? TriggeredAt, bool Test,
    string Body, bool Sample = false, string Source = CommerceRules.Shopify);
public sealed record ReceiveResult(string Outcome, Guid? EventId, string? Note = null);
public sealed record CommerceRunResult(int Done, int Skipped, int Failed, int Dead)
{
    public static readonly CommerceRunResult None = new(0, 0, 0, 0);
    public int Total => Done + Skipped + Failed + Dead;
}

/// Day 17: the front door of the pipeline. Stores a verified delivery once (by its delivery id) and wakes the worker;
/// a delivery seen before is answered "Duplicate" and not stored again. The caller has set the workspace.
public sealed class CommerceInbox(CrmDb db, TimeProvider clock, CommerceSignal signal)
{
    public async Task<ReceiveResult> ReceiveAsync(CommerceDelivery d, CancellationToken ct)
    {
        var existing = await db.CommerceEvents.AsNoTracking()
            .Where(e => e.Source == d.Source && e.DeliveryId == d.DeliveryId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (existing is not null) return new ReceiveResult("Duplicate", existing, "This delivery arrived before; it was not stored again.");

        var now = clock.GetUtcNow().UtcDateTime;
        var handled = d.Source == Payments.PaymentRules.Razorpay ? Payments.PaymentRules.Handles(d.Topic) : CommerceRules.Handles(d.Topic);
        var ev = new CommerceEvent
        {
            Source = d.Source,
            DeliveryId = CommerceRules.Cut(d.DeliveryId, 100), EventId = d.EventId is null ? null : CommerceRules.Cut(d.EventId, 100),
            Topic = CommerceRules.Cut(d.Topic, 60), Shop = CommerceRules.Cut(d.Shop, 120), ResourceId = (d.Source == Payments.PaymentRules.Razorpay ? d.EventId : CommerceRules.ResourceId(d.Body)) is { } r
                ? CommerceRules.Cut(r, 40) : null,
            Test = d.Test, Sample = d.Sample, TriggeredAt = d.TriggeredAt, ReceivedAt = now, Payload = d.Body,
            Status = handled ? CommerceEventStatus.Pending : CommerceEventStatus.Skipped, NextAttemptAt = now,
            ProcessedAt = handled ? null : now, Note = handled ? null : $"GrowthDesk doesn't use {d.Source} {d.Topic} events.",
        };
        db.CommerceEvents.Add(ev);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // the same delivery arrived twice at once and the other copy won
            db.ChangeTracker.Clear();
            return new ReceiveResult("Duplicate", null, "This delivery arrived twice at once; it was stored once.");
        }
        if (handled) signal.Poke();
        return new ReceiveResult(handled ? "Queued" : "Ignored", ev.Id, ev.Note);
    }
}

/// Day 17: applies waiting deliveries, oldest store action first. Each delivery gets its own scope, so a failure rolls
/// back only its own changes; a failed one is tried again after CommerceRules.Backoff and becomes Dead after
/// CommerceRules.MaxAttempts tries. The worker calls this every few seconds; the tests call it with their own clock.
public sealed class CommerceProcessor(IServiceScopeFactory scopes, ILogger<CommerceProcessor> log)
{
    // Day 20: one pass at a time in this process. The worker and a request that applies its own samples at once (the
    // wholesale samples) could otherwise take the same deliveries together, and one of them would fail to save.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<CommerceRunResult> RunOnceAsync(DateTime nowUtc, CancellationToken ct, Guid? onlyWorkspace = null)
    {
        await _gate.WaitAsync(ct);
        try { return await RunPassAsync(nowUtc, ct, onlyWorkspace); }
        finally { _gate.Release(); }
    }

    private async Task<CommerceRunResult> RunPassAsync(DateTime nowUtc, CancellationToken ct, Guid? onlyWorkspace)
    {
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            due = await db.CommerceEvents.IgnoreQueryFilters()
                .Where(e => (e.Status == CommerceEventStatus.Pending || e.Status == CommerceEventStatus.Failed) && e.NextAttemptAt <= nowUtc
                    && (onlyWorkspace == null || e.WorkspaceId == onlyWorkspace)
                    // Day 36: a paused queue keeps its deliveries until a manager resumes it
                    && !db.Workspaces.Any(w => w.Id == e.WorkspaceId
                        && w.Paused.Contains(e.Source == Payments.PaymentRules.Razorpay ? PauseRules.Payments : PauseRules.Store)))
                .OrderBy(e => e.TriggeredAt ?? e.ReceivedAt).ThenBy(e => e.ReceivedAt)
                .Take(100).Select(e => e.Id).ToListAsync(ct);
        }

        var result = CommerceRunResult.None;
        foreach (var id in due)
        {
            var status = await ApplyOneAsync(id, nowUtc, ct);
            result = status switch
            {
                CommerceEventStatus.Done => result with { Done = result.Done + 1 },
                CommerceEventStatus.Skipped => result with { Skipped = result.Skipped + 1 },
                CommerceEventStatus.Failed => result with { Failed = result.Failed + 1 },
                CommerceEventStatus.Dead => result with { Dead = result.Dead + 1 },
                _ => result,
            };
        }
        if (result.Total > 0)
            log.LogInformation("Commerce: {Done} applied, {Skipped} skipped, {Failed} to retry, {Dead} dead", result.Done, result.Skipped,
                result.Failed, result.Dead);
        return result;
    }

    private async Task<CommerceEventStatus?> ApplyOneAsync(Guid id, DateTime now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var wsId = await db.CommerceEvents.IgnoreQueryFilters().Where(e => e.Id == id).Select(e => (Guid?)e.WorkspaceId).FirstOrDefaultAsync(ct);
        if (wsId is null) return null;
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == wsId, ct);
        sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
        var ev = await db.CommerceEvents.FirstAsync(e => e.Id == id, ct);
        if (ev.Status is not (CommerceEventStatus.Pending or CommerceEventStatus.Failed)) return null;
        if (ws.IsPaused(PauseRules.QueueOf(ev.Source))) return null;   // Day 36: paused since the list was read

        try
        {
            // the delivery's changes and its new status are saved together
            var applied = ev.Source == Payments.PaymentRules.Razorpay
                ? await sp.GetRequiredService<Payments.PaymentHandler>().ApplyAsync(ws, ev, ct)   // Day 22
                : await sp.GetRequiredService<CommerceHandler>().ApplyAsync(ws, ev, ct);
            ev.Attempts++;
            ev.Status = applied.Skipped ? CommerceEventStatus.Skipped : CommerceEventStatus.Done;
            ev.Note = CommerceRules.Cut(applied.Note, 500);
            ev.ProcessedAt = now;
            await db.SaveChangesAsync(ct);
            return ev.Status;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();   // drop this delivery's half-made changes
            var row = await db.CommerceEvents.FirstAsync(e => e.Id == id, ct);
            row.Attempts++;
            row.FailedAt = now;
            row.Status = row.Attempts >= CommerceRules.MaxAttempts ? CommerceEventStatus.Dead : CommerceEventStatus.Failed;
            row.Note = CommerceRules.Cut(ex is CommerceNotReadyException or System.Text.Json.JsonException
                ? ex.Message : $"{ex.GetType().Name}: {ex.Message}", 500);
            if (row.Status == CommerceEventStatus.Failed) row.NextAttemptAt = now + CommerceRules.Backoff(row.Attempts);
            await db.SaveChangesAsync(ct);
            if (ex is not CommerceNotReadyException)
                log.LogWarning("Commerce delivery {Id} ({Topic}) failed, attempt {Attempt}: {Reason}", id, row.Topic, row.Attempts, ex.Message);
            return row.Status;
        }
    }
}

/// Day 17: wakes the worker as soon as a delivery is stored, so it is applied within a second or two.
public sealed class CommerceSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Poke()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* already awake */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _wake.WaitAsync(timeout, ct);
}

/// Runs the processor when poked and every Commerce:PollSeconds (10 by default) for the retries; 0 switches it off,
/// as the tests do.
public sealed class CommerceWorker(CommerceProcessor processor, CommerceSignal signal, IConfiguration config, TimeProvider clock,
    ILogger<CommerceWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Commerce:PollSeconds", 10);
        if (seconds <= 0)
        {
            log.LogInformation("Commerce worker is off (Commerce:PollSeconds = 0)");
            return;
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await processor.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Commerce pass failed: {Reason}", ex.Message);
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(seconds), ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
