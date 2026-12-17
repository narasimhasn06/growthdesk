using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record CallSummaryRow(Guid Id, Guid? ContactId, string? ContactName, string From, string Outcome, string? Agent, DateTime At,
    int? DurationSeconds, string? Title, string? Summary, IReadOnlyList<string> Actions, string? Interest, string? Timeframe, bool FollowUp,
    DateTime? FollowedUpAt, string? FollowedUpBy, Guid? DraftId, string? DraftStatus, string? DraftChannel, string? Reason, string? TextBack,
    string? AnalysedBy, int? AiTokens = null, decimal? AiCostUsd = null, string? AnalysisNote = null);
public sealed record CallDetail(CallSummaryRow Call, string? Transcript, string? Result, string? CallerName, string? Intent);
public sealed record CallListView(bool Enabled, int Hour, string TimeZone, DateOnly? SentOn, bool WebhookSecretSet,
    IReadOnlyList<CallListRow> Rows);
public sealed record CallListSettingsBody(bool? Enabled, int? Hour);

/// Day 14: call summaries and the call list.
/// Public: POST /api/hooks/voice/post-call, ElevenLabs' post-call webhook, checked with its HMAC signature
/// (Voice:WebhookSecret). The team: recent calls with their summaries, one call with its transcript, "Done" for a
/// call the team has dealt with, and the prioritised call list (live, and sent each morning).
public static class VoiceCallEndpoints
{
    public const string SecretConfig = "Voice:WebhookSecret";
    private const int MaxBody = 2 * 1024 * 1024;

    public static void MapPostCallHook(this WebApplication app) =>
        app.MapPost($"{BookingEndpoints.HookPath}/post-call", PostCall).AllowAnonymous();

    public static void MapVoiceCallEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/calls", Recent);
        w.MapGet("/calls/{id:guid}", One);
        w.MapPost("/calls/{id:guid}/done", Done);
        w.MapGet("/call-list", List);
        w.MapPut("/call-list/settings", SaveSettings);
        w.MapPost("/call-list/send", SendNow);
    }

    // ---- ElevenLabs ----

    private static async Task<IResult> PostCall(HttpRequest request, IConfiguration config, CrmDb db, WorkspaceAccess access,
        VoiceCallService calls, TimeProvider clock, ILogger<VoiceCallService> log, CancellationToken ct)
    {
        if (request.ContentLength is > MaxBody) return Results.Problem("Too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(ct);
        if (!PostCallParser.SignatureValid(request.Headers[PostCallParser.SignatureHeader].FirstOrDefault(), body, config[SecretConfig],
                clock.GetUtcNow().UtcDateTime))
            return Results.Problem("The webhook signature didn't match.", statusCode: StatusCodes.Status401Unauthorized);

        PostCall? pc;
        try
        {
            using var doc = JsonDocument.Parse(body);
            pc = PostCallParser.Parse(doc.RootElement);
        }
        catch (JsonException)
        {
            return Results.Problem("Not JSON.", statusCode: StatusCodes.Status400BadRequest);
        }
        if (pc is null) return Results.Ok(new PostCallResult("Ignored", "Not a post-call transcription."));

        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.VoiceAgentId == pc.AgentId, ct);
        if (ws is null)
        {
            log.LogWarning("Post-call webhook for agent {Agent}: no workspace uses it", pc.AgentId);
            return Results.Ok(new PostCallResult("Ignored", "No workspace uses this agent."));
        }
        access.Set(ws, null, MemberRole.Manager);
        return Results.Ok(await calls.FileAsync(ws, pc, ct));
    }

    // ---- the team ----

    private static async Task<IResult> Recent(CrmDb db, WorkspaceAccess access, TimeProvider clock, int? days, bool? waiting, CancellationToken ct)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-Math.Clamp(days ?? 14, 1, 90));
        // a seat sees calls of its own contacts; calls with no contact (no number given) only managers see
        var q = db.Calls.AsNoTracking().Where(c => c.At >= since
            && (c.ContactId == null ? access.CanManage : db.Contacts.Any(x => x.Id == c.ContactId)));
        if (waiting == true)   // a sent follow-up counts as dealt with, as on the call list
            q = q.Where(c => c.FollowUp && c.FollowedUpAt == null && (c.DraftId == null
                || !db.ReplyDrafts.Any(d => d.Id == c.DraftId && (d.Status == DraftStatus.Approved || d.Status == DraftStatus.Edited))));
        return Results.Ok(await RowsAsync(db, q.OrderByDescending(c => c.At).Take(200), ct));
    }

    private static async Task<List<CallSummaryRow>> RowsAsync(CrmDb db, IQueryable<CallLog> q, CancellationToken ct)
    {
        var calls = await q.ToListAsync(ct);
        var contactIds = calls.Where(c => c.ContactId != null).Select(c => c.ContactId!.Value).Distinct().ToList();
        var names = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim(), ct);
        var draftIds = calls.Where(c => c.DraftId != null).Select(c => c.DraftId!.Value).ToList();
        var drafts = await db.ReplyDrafts.AsNoTracking().Where(d => draftIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        return calls.Select(c =>
        {
            ReplyDraft? d = c.DraftId is { } id && drafts.TryGetValue(id, out var x) ? x : null;
            return new CallSummaryRow(c.Id, c.ContactId, c.ContactId is { } cid && names.TryGetValue(cid, out var n) ? n : c.CallerName, c.From,
                c.Outcome.ToString(), c.Agent, c.At, c.DurationSeconds, c.Title, c.Summary, c.Actions, c.Interest?.ToString(), c.Timeframe,
                c.FollowUp, c.FollowedUpAt, c.FollowedUpBy, c.DraftId, d?.Status.ToString(), d?.Channel.ToString(), c.Reason, c.TextBack,
                c.AnalysedBy, c.AiInputTokens is null && c.AiOutputTokens is null ? null : (c.AiInputTokens ?? 0) + (c.AiOutputTokens ?? 0),
                c.AiCostUsd, c.AnalysisNote);
        }).ToList();
    }

    private static async Task<IResult> One(Guid id, CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        var q = db.Calls.AsNoTracking().Where(c => c.Id == id
            && (c.ContactId == null ? access.CanManage : db.Contacts.Any(x => x.Id == c.ContactId)));
        var row = (await RowsAsync(db, q, ct)).SingleOrDefault();
        if (row is null) return CrmResults.NotFound("Call");
        var c = await q.SingleAsync(ct);
        return Results.Ok(new CallDetail(row, c.Transcript, c.Result, c.CallerName, c.Intent));
    }

    /// The team dealt with this call (rang them back, for example): it leaves the call list.
    private static async Task<IResult> Done(Guid id, CrmDb db, WorkspaceAccess access, TimeProvider clock, ClaimsPrincipal user,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == id
            && (c.ContactId == null ? access.CanManage : db.Contacts.Any(x => x.Id == c.ContactId)), ct);
        if (call is null) return CrmResults.NotFound("Call");
        if (call.FollowedUpAt is not null) return CrmResults.Conflict("This call is marked done already.");
        call.FollowedUpAt = clock.GetUtcNow().UtcDateTime;
        // the member's name in this workspace, as the Bookings page shows it; else the sign-in's name or email
        var member = access.MemberId is { } mid
            ? await db.Members.AsNoTracking().Where(m => m.Id == mid).Select(m => m.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        call.FollowedUpBy = InboxText.Cut(
            !string.IsNullOrWhiteSpace(member) ? member : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team", 80);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Done", "Call", id.ToString(), access.AuditTag);
        return Results.Ok((await RowsAsync(db, db.Calls.AsNoTracking().Where(c => c.Id == id), ct)).Single());
    }

    private static async Task<IResult> List(CrmDb db, WorkspaceAccess access, CallListService list, IConfiguration config, int? take,
        CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var rows = await list.BuildAsync(ws, Math.Clamp(take ?? CallListRules.MaxRows, 1, 50), ct);
        return Results.Ok(new CallListView(ws.CallListEnabled, ws.CallListHour, ws.TimeZone, ws.CallListSentOn,
            config[SecretConfig] is { Length: > 0 }, rows));
    }

    private static async Task<IResult> SaveSettings(CallListSettingsBody req, CrmDb db, WorkspaceAccess access, CallListService list,
        IConfiguration config, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the call list.");
        if (req.Hour is < 5 or > 12) return CrmResults.Invalid("hour", "Send it between 5am and 12pm.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        if (req.Enabled is { } on) ws.CallListEnabled = on;
        if (req.Hour is { } h) ws.CallListHour = h;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "CallList", ws.Slug, $"{access.AuditTag} enabled={ws.CallListEnabled} hour={ws.CallListHour}");
        return await List(db, access, list, config, null, ct);
    }

    /// Sends today's list now (for a demo, or after changing the settings). Counts as today's send.
    private static async Task<IResult> SendNow(CrmDb db, WorkspaceAccess access, CallListService list, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can send the call list.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var sent = await list.SendAsync(ws, ct);
        await audit.WriteAsync("Send", "CallList", ws.Slug, $"{access.AuditTag} {sent.Rows} rows; Telegram {sent.Telegram}; Email {sent.Email}");
        return Results.Ok(sent);
    }
}
