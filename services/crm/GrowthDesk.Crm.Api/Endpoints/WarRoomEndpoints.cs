using System.Security.Claims;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.WarRoom;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record WarRoomBadge(int Open, int Paused);
public sealed record IncidentRow(Guid Id, string Title, string Status, int Failures, DateTime OpenedAt, string OpenedBy, DateTime LastAt, DateTime? ClosedAt,
    string? ClosedBy, string? Cause, string? AlertNote);
/// State: "Failed", "Waiting" (back in its queue), "Solved", or "" for a refused message, which nobody can send again here.
public sealed record IncidentFailureRow(string Kind, string What, DateTime At, string State);
public sealed record IncidentNoteRow(DateTime At, string By, string Text);
public sealed record IncidentView(IncidentRow Incident, IReadOnlyList<IncidentFailureRow> Failures, IReadOnlyList<IncidentNoteRow> Notes);
public sealed record PauseRow(string Name, DateTime PausedAt, string PausedBy, string Reason, DateTime? ResumedAt, string? ResumedBy, string? Outcome);
public sealed record WarRoomView(IReadOnlyList<FailedRow> Failed, IReadOnlyList<AutomationRow> Automations, IReadOnlyList<IncidentRow> Incidents,
    IReadOnlyList<PauseRow> Pauses, bool SampleReady);

public sealed record PauseBody(string? Key, string? Reason);
public sealed record ResumeBody(string? Key);
public sealed record ResumeResult(AutomationRow Automation, string Outcome);
public sealed record ReplayBody(string? Kind, string? Id);
public sealed record IncidentBody(string? Title, string? Text);
public sealed record IncidentNoteBody(string? Text);
public sealed record IncidentCloseBody(string? Cause);

/// Day 36: the war room. Members read. Anyone who works in the workspace pauses, writes down an incident and adds notes; a manager
/// replays, resumes and closes. Claude's connector may only read.
public static class WarRoomEndpoints
{
    public static void MapWarRoomEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/war-room", View);
        w.MapGet("/war-room/badge", Badge);
        w.MapPost("/war-room/replay", Replay);
        w.MapPost("/war-room/pause", Pause);
        w.MapPost("/war-room/resume", Resume);
        w.MapPost("/war-room/sample", Sample);
        w.MapGet("/war-room/incidents/{id:guid}", One);
        w.MapPost("/war-room/incidents", Open);
        w.MapPost("/war-room/incidents/{id:guid}/notes", AddNote);
        w.MapPost("/war-room/incidents/{id:guid}/close", Close);
    }

    private static async Task<string> Who(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        return CommerceRules.Cut(!string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team", 120);
    }

    private static async Task<IResult> Run(bool allowed, string refusal, Func<Task<IResult>> work)
    {
        if (!allowed) return CrmResults.Forbidden(refusal);
        try { return await work(); }
        catch (WarRoomRefused r) when (r.Field is { } field) { return CrmResults.Invalid(field, r.Message); }
        catch (WarRoomRefused r) { return Results.Problem(r.Message, statusCode: r.Status); }
    }

    private const string ReadOnly = "Your role in this workspace is read-only.";

    // ---- reading ----

    private static IncidentRow Row(Incident i) => new(i.Id, i.Title, i.Status.ToString(), i.Failures, i.OpenedAt, i.OpenedBy, i.LastAt, i.ClosedAt, i.ClosedBy, i.Cause, i.AlertNote);

    private static async Task<IResult> View(CrmDb db, WorkspaceAccess access, PauseService pauses, ReplayService replays, CancellationToken ct)
    {
        var failed = await replays.ListAsync(ct);
        var automations = await pauses.ListAsync(ct);
        var incidents = await db.Incidents.AsNoTracking().OrderBy(i => i.Status == IncidentStatus.Closed).ThenByDescending(i => i.OpenedAt).Take(50).ToListAsync(ct);
        var history = await db.Pauses.AsNoTracking().OrderByDescending(p => p.PausedAt).Take(20).ToListAsync(ct);
        return Results.Ok(new WarRoomView(failed, automations, incidents.Select(Row).ToList(),
            history.Select(p => new PauseRow(p.Name, p.PausedAt, p.PausedBy, p.Reason, p.ResumedAt, p.ResumedBy, p.Outcome)).ToList(),
            automations.Any(a => a.Key == PauseRules.Store && a.State == "Running")));
    }

    private static async Task<IResult> Badge(CrmDb db, CancellationToken ct) => Results.Ok(new WarRoomBadge(
        await db.Incidents.CountAsync(i => i.Status == IncidentStatus.Open, ct), await db.Pauses.CountAsync(p => p.ResumedAt == null, ct)));

    private static async Task<IResult> One(Guid id, CrmDb db, CancellationToken ct)
    {
        var i = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return i is null ? CrmResults.NotFound("Incident") : Results.Ok(await ViewAsync(db, i, ct));
    }

    private static async Task<IncidentView> ViewAsync(CrmDb db, Incident i, CancellationToken ct)
    {
        var failures = await db.IncidentFailures.AsNoTracking().Where(f => f.IncidentId == i.Id).OrderByDescending(f => f.At).Take(100).ToListAsync(ct);
        var notes = await db.IncidentNotes.AsNoTracking().Where(n => n.IncidentId == i.Id).OrderBy(n => n.At).ThenBy(n => n.Id).Take(200).ToListAsync(ct);
        List<Guid> Ids(string kind) => failures.Where(f => f.Kind == kind).Select(f => Guid.Parse(f.RefId)).ToList();

        var states = new Dictionary<(string, string), string>();
        var deliveries = Ids(FailureKinds.Delivery);
        foreach (var e in await db.CommerceEvents.AsNoTracking().Where(e => deliveries.Contains(e.Id)).Select(e => new { e.Id, e.Status }).ToListAsync(ct))
            states[(FailureKinds.Delivery, e.Id.ToString())] = e.Status switch
            {
                CommerceEventStatus.Pending => "Waiting",
                CommerceEventStatus.Failed or CommerceEventStatus.Dead => "Failed",
                _ => "Solved",
            };
        var grants = Ids(FailureKinds.Access);
        foreach (var g in await db.AccessGrants.AsNoTracking().Where(g => grants.Contains(g.Id)).Select(g => new { g.Id, g.ProviderState }).ToListAsync(ct))
            states[(FailureKinds.Access, g.Id.ToString())] = g.ProviderState == "Failed" ? "Failed" : "Solved";
        var alerts = failures.Where(f => f.Kind == FailureKinds.Alert).Select(f => long.Parse(f.RefId, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        foreach (var a in await db.JourneyEvents.AsNoTracking().Where(e => alerts.Contains(e.Id)).Select(e => new { e.Id, e.Outcome }).ToListAsync(ct))
            states[(FailureKinds.Alert, a.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))] = a.Outcome == "Failed" ? "Failed" : "Solved";
        var pauses = Ids(FailureKinds.Pause);
        foreach (var p in await db.Pauses.AsNoTracking().Where(p => pauses.Contains(p.Id)).Select(p => new { p.Id, p.ResumedAt }).ToListAsync(ct))
            states[(FailureKinds.Pause, p.Id.ToString())] = p.ResumedAt is null ? "Failed" : "Solved";
        return new(Row(i), failures.Select(f => new IncidentFailureRow(f.Kind, f.What, f.At, states.GetValueOrDefault((f.Kind, f.RefId), ""))).ToList(),
            notes.Select(n => new IncidentNoteRow(n.At, n.By, n.Text)).ToList());
    }

    /// Writes a line into the open incident about this cause, if there is one.
    private static async Task NoteAsync(CrmDb db, string key, string by, string text, DateTime now, CancellationToken ct)
    {
        if (await db.Incidents.Where(i => i.Key == key && i.Status == IncidentStatus.Open).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct) is not { } id) return;
        db.IncidentNotes.Add(new IncidentNote { IncidentId = id, At = now, By = by, Text = CommerceRules.Cut(text, IncidentRules.MaxText) });
        await db.SaveChangesAsync(ct);
    }

    // ---- replay, pause, resume ----

    private static Task<IResult> Replay(ReplayBody req, CrmDb db, WorkspaceAccess access, ReplayService replays, ClaimsPrincipal user, IAuditLog audit,
        TimeProvider clock, CancellationToken ct) => Run(access.CanManage, "Only a workspace manager can replay what failed.", async () =>
    {
        var by = await Who(db, access, user, ct);
        var result = await replays.ReplayAsync(req.Kind, req.Id, by, ct);
        db.ChangeTracker.Clear();
        var kind = req.Kind!.Trim().ToLowerInvariant();
        await NoteAsync(db, kind, by, $"Replay: {result.Message}", clock.GetUtcNow().UtcDateTime, ct);
        await audit.WriteAsync("Replay", "WarRoom", req.Id ?? $"all {kind}", $"{access.AuditTag} {kind}: {result.Done} done, {result.Failed} failed");
        return Results.Ok(result);
    });

    private static Task<IResult> Pause(PauseBody req, CrmDb db, WorkspaceAccess access, PauseService pauses, ClaimsPrincipal user, IAuditLog audit,
        TimeProvider clock, CancellationToken ct) => Run(access.CanEdit, ReadOnly, async () =>
    {
        var by = await Who(db, access, user, ct);
        var row = await pauses.PauseAsync(req.Key, req.Reason, by, ct);
        await NoteAsync(db, row.Key, by, $"Paused {row.Name}: {row.Reason}", clock.GetUtcNow().UtcDateTime, ct);
        await audit.WriteAsync("Pause", "Automation", row.Key, $"{access.AuditTag} {row.Name}: {row.Reason}");
        return Results.Ok(row);
    });

    private static Task<IResult> Resume(ResumeBody req, CrmDb db, WorkspaceAccess access, PauseService pauses, ClaimsPrincipal user, IAuditLog audit,
        TimeProvider clock, CancellationToken ct) => Run(access.CanManage, "Only a workspace manager can resume an automation.", async () =>
    {
        var by = await Who(db, access, user, ct);
        var (row, outcome) = await pauses.ResumeAsync(req.Key, by, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        await NoteAsync(db, row.Key, by, $"Resumed {row.Name}. {outcome}", now, ct);
        await NoteAsync(db, IncidentRules.PausePrefix + row.Key, by, $"Resumed. {outcome}", now, ct);
        await audit.WriteAsync("Resume", "Automation", row.Key, $"{access.AuditTag} {row.Name}: {outcome}");
        return Results.Ok(new ResumeResult(row, outcome));
    });

    /// A refund whose order never came, on its last try, so it fails for good at once; then its order. The replay succeeds. Everything
    /// goes through the real queue and handlers.
    private static Task<IResult> Sample(CrmDb db, WorkspaceAccess access, CommerceInbox inbox, CommerceProcessor processor, IncidentWatcher watcher,
        WarRoomSignal signal, IAuditLog audit, TimeProvider clock, CancellationToken ct) => Run(access.CanManage, "Only a workspace manager can make a sample failure.", async () =>
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        if (ws.ShopDomain.Length == 0) throw new WarRoomRefused(409, "The sample needs a connected Shopify store. Northpaw Treats has one.");
        if (ws.IsPaused(PauseRules.Store)) throw new WarRoomRefused(409, "The store webhooks are paused, so the sample would only wait. Resume them first.");
        var now = clock.GetUtcNow().UtcDateTime;
        var parts = CommerceSamples.Build("refund-first", ws.ShopDomain, now, Random.Shared, ws.ShopCurrency.Length == 3 ? ws.ShopCurrency : ws.Currency);
        var refund = parts[0].Delivery;
        var ev = new CommerceEvent
        {
            Source = refund.Source, DeliveryId = refund.DeliveryId, Topic = refund.Topic, Shop = refund.Shop, ResourceId = CommerceRules.ResourceId(refund.Body),
            Sample = true, ReceivedAt = now, Payload = refund.Body, Status = CommerceEventStatus.Pending, Attempts = CommerceRules.MaxAttempts - 1, NextAttemptAt = now,
        };
        db.CommerceEvents.Add(ev);
        await db.SaveChangesAsync(ct);
        await processor.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct, ws.Id);
        await inbox.ReceiveAsync(parts[1].Delivery, ct);
        await processor.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct, ws.Id);
        await watcher.WatchAsync(ws, ct);
        signal.Poke();   // the worker sends the alert
        await audit.WriteAsync("Sample", "WarRoom", ev.Id.ToString(), access.AuditTag);
        return Results.Ok(new { ev.Id, Message = "A refund came before its order and failed for good. Its order is here now, so a replay will work." });
    });

    // ---- incidents ----

    private static Task<IResult> Open(IncidentBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock, CancellationToken ct) =>
        Run(access.CanEdit, ReadOnly, async () =>
        {
            var title = req.Title?.Trim() ?? "";
            if (title.Length is < 3 or > IncidentRules.MaxTitle) throw new WarRoomRefused(400, $"Use 3 to {IncidentRules.MaxTitle} characters.", "title");
            if (IncidentRules.CheckText(req.Text, "what happened") is { } problem) throw new WarRoomRefused(400, problem, "text");
            var by = await Who(db, access, user, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var i = new Incident { Title = title, OpenedAt = now, OpenedBy = by, LastAt = now };
            db.Incidents.Add(i);
            db.IncidentNotes.Add(new IncidentNote { IncidentId = i.Id, At = now, By = by, Text = req.Text!.Trim() });
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Open", "Incident", i.Id.ToString(), $"{access.AuditTag} {i.Title}");
            return Results.Ok(await ViewAsync(db, i, ct));
        });

    private static Task<IResult> AddNote(Guid id, IncidentNoteBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock,
        CancellationToken ct) => Run(access.CanEdit, ReadOnly, async () =>
    {
        if (IncidentRules.CheckText(req.Text, "the note") is { } problem) throw new WarRoomRefused(400, problem, "text");
        var i = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new WarRoomRefused(404, "Incident not found.");
        db.IncidentNotes.Add(new IncidentNote { IncidentId = id, At = clock.GetUtcNow().UtcDateTime, By = await Who(db, access, user, ct), Text = req.Text!.Trim() });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Note", "Incident", id.ToString(), access.AuditTag);
        return Results.Ok(await ViewAsync(db, i, ct));
    });

    private static Task<IResult> Close(Guid id, IncidentCloseBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock,
        CancellationToken ct) => Run(access.CanManage, "Only a workspace manager can close an incident.", async () =>
    {
        if (IncidentRules.CheckText(req.Cause, "the cause") is { } problem) throw new WarRoomRefused(400, problem, "cause");
        if (!await db.Incidents.AnyAsync(x => x.Id == id, ct)) throw new WarRoomRefused(404, "Incident not found.");
        var by = await Who(db, access, user, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var cause = req.Cause!.Trim();
        var closed = await db.Incidents.Where(x => x.Id == id && x.Status == IncidentStatus.Open).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, IncidentStatus.Closed)
            .SetProperty(x => x.ClosedAt, now).SetProperty(x => x.ClosedBy, by).SetProperty(x => x.Cause, cause), ct);
        if (closed == 0) throw new WarRoomRefused(409, "This incident is closed already.");
        await audit.WriteAsync("Close", "Incident", id.ToString(), $"{access.AuditTag} {cause}");
        return Results.Ok(await ViewAsync(db, await db.Incidents.AsNoTracking().SingleAsync(x => x.Id == id, ct), ct));
    });
}
