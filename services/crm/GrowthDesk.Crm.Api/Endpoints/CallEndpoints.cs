using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record CallSettingsView(bool Enabled, string ForwardTo, string Text, string DefaultText, string? Number,
    int MissedLast7Days, int TextedBackLast7Days, int AnsweredLast7Days);
public sealed record CallSettingsBody(bool? Enabled, string? ForwardTo, string? Text);
public sealed record CallRow(Guid Id, string Outcome, string? Reason, int? DurationSeconds, DateTime At, string? TextBack, string From,
    string? Agent, string? Summary = null, IReadOnlyList<string>? Actions = null, bool FollowUp = false, DateTime? FollowedUpAt = null);
public sealed record SimulateCallBody(string? From, string? Name, bool? Answered);

/// Day 12: calls. /internal/calls/* from the Messaging service (Twilio Voice webhooks; shared key, not routed by the
/// gateway): what to do with a call coming in, and how it ended. The workspace's settings, a contact's call log, and
/// a simulator for managers, so the text-back can be shown without a phone line.
public static class CallEndpoints
{
    public static void MapCallHooks(this WebApplication app)
    {
        app.MapPost("/internal/calls/incoming", Incoming).AllowAnonymous();
        app.MapPost("/internal/calls/completed", Completed).AllowAnonymous();
    }

    public static void MapCallEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/calls/settings", Get);
        w.MapPut("/calls/settings", Save);
        w.MapGet("/contacts/{id:guid}/calls", ForContact);
        w.MapPost("/calls/simulate", Simulate);
    }

    // ---- from the Messaging service ----

    /// The workspace is the one whose SMS number was called (one Twilio number takes texts and calls).
    private static async Task<Workspace?> HomeAsync(CrmDb db, string? account, CancellationToken ct)
    {
        var number = account?.Trim();
        if (string.IsNullOrEmpty(number)) return null;
        var home = await db.InboxChannels.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Channel == MessageChannel.Sms && c.Address == number && c.Active, ct);
        return home is null ? null : await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == home.WorkspaceId, ct);
    }

    private static async Task<IResult> Incoming(CallIncoming req, HttpRequest request, IConfiguration config, CrmDb db, CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        var ws = await HomeAsync(db, req.Account, ct);
        return Results.Ok(ws is null
            ? new CallPlan("Ignored", null, CallRules.RingSeconds, "Sorry, this number is not in use.", "No workspace uses this number.")
            : CallRules.Plan(ws));
    }

    private static async Task<IResult> Completed(CallReport req, HttpRequest request, IConfiguration config, CrmDb db, WorkspaceAccess access,
        CallService calls, ILogger<CallService> log, CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        var ws = await HomeAsync(db, req.Account, ct);
        if (ws is null)
        {
            log.LogWarning("Calls: no workspace has an active SMS number {Account}; call not filed", req.Account);
            return Results.Ok(new CallResult("Ignored", "No workspace uses this number."));
        }
        access.Set(ws, null, MemberRole.Manager);
        return Results.Ok(await calls.ReportAsync(ws, req, ct));
    }

    // ---- the team ----

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await ViewAsync(db, access, clock, ct));

    private static async Task<CallSettingsView> ViewAsync(CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var number = await db.InboxChannels.AsNoTracking().Where(c => c.Channel == MessageChannel.Sms && c.Active)
            .OrderBy(c => c.CreatedAt).Select(c => c.Address).FirstOrDefaultAsync(ct);
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        var recent = await db.Calls.AsNoTracking().Where(c => c.At > since)
            .Select(c => new { c.Outcome, Texted = c.OutboundId != null }).ToListAsync(ct);
        // A seat sees the workspace's number and settings, but only managers may change them (Save).
        return new CallSettingsView(ws.MissedCallEnabled, ws.MissedCallForwardTo, ws.MissedCallText, CallRules.DefaultText, number,
            recent.Count(c => c.Outcome == CallOutcome.Missed), recent.Count(c => c.Texted), recent.Count(c => c.Outcome == CallOutcome.Answered));
    }

    private static async Task<IResult> Save(CallSettingsBody req, CrmDb db, WorkspaceAccess access, TimeProvider clock, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change call settings.");
        var ws = await db.Workspaces.SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var problems = new Dictionary<string, string[]>();
        string? forward = null;
        if (req.ForwardTo is { } f)
        {
            forward = f.Trim().Length == 0 ? "" : PhoneNumbers.Normalize(f, ws.DefaultCountry);
            if (forward is null) problems["forwardTo"] = ["Enter a full phone number, e.g. +44 7700 900123."];
        }
        var text = req.Text is null ? null : System.Text.RegularExpressions.Regex.Replace(req.Text, @"\s+", " ").Trim();
        if (text is { Length: > CallRules.MaxText }) problems["text"] = [$"Keep the text to {CallRules.MaxText} characters."];
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        if (forward is not null) ws.MissedCallForwardTo = forward;
        if (text is not null) ws.MissedCallText = text;
        if (req.Enabled is { } on) ws.MissedCallEnabled = on;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Calls", ws.Slug, $"{access.AuditTag} enabled={ws.MissedCallEnabled} ring={(ws.MissedCallForwardTo.Length > 0)}");
        return Results.Ok(await ViewAsync(db, access, clock, ct));
    }

    private static async Task<IResult> ForContact(Guid id, CrmDb db, CancellationToken ct)
    {
        // The contact query applies the seat filter: a seat sees the calls of its own contacts only.
        if (!await db.Contacts.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Contact");
        var rows = await db.Calls.AsNoTracking().Where(c => c.ContactId == id).OrderByDescending(c => c.At).Take(50)
            .Select(c => new CallRow(c.Id, c.Outcome.ToString(), c.Reason, c.DurationSeconds, c.At, c.TextBack, c.From, c.Agent,
                c.Summary, c.Actions, c.FollowUp, c.FollowedUpAt)).ToListAsync(ct);
        return Results.Ok(rows);
    }

    /// A made-up call, as if Twilio had just reported it: for demos and tests, with no phone line.
    private static async Task<IResult> Simulate(SimulateCallBody req, CrmDb db, WorkspaceAccess access, CallService calls, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can simulate calls.");
        if (string.IsNullOrWhiteSpace(req.From)) return CrmResults.Invalid("from", "Say who is calling: a phone number.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var number = await db.InboxChannels.AsNoTracking().Where(c => c.Channel == MessageChannel.Sms && c.Active)
            .OrderBy(c => c.CreatedAt).Select(c => c.Address).FirstOrDefaultAsync(ct);
        var answered = req.Answered == true;
        var result = await calls.ReportAsync(ws, new CallReport(number, req.From, req.Name, $"sim-{Guid.NewGuid():N}",
            answered ? "answered" : "missed", answered ? null : "Simulated: no answer", answered ? 95 : null, null), ct);
        await audit.WriteAsync("Simulate", "Call", result.CallId?.ToString() ?? "-", $"{access.AuditTag} {result.Outcome}");
        return result.Outcome == "Ignored" ? CrmResults.Invalid("from", result.Reason) : Results.Ok(result);
    }
}
