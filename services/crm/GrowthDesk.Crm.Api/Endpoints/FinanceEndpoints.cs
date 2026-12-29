using System.Security.Claims;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Finance;
using GrowthDesk.Crm.Api.Voice;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Day is 0 (Sunday) to 6.
public sealed record FinanceSettings(bool Enabled, int Day, int Hour, string TimeZone);
public sealed record FinanceSettingsBody(bool? Enabled, int? Day, int? Hour);
public sealed record FinanceReportView(DateOnly WeekStart, string Status, int Attempts, DateTime ClaimedAt, DateTime? SentAt, string By, string Opening,
    string Body, string Result);
/// Connected is false when this workspace has no books.
public sealed record FinanceView(bool Connected, FinanceSettings Settings, FinanceReportView? Last);
public sealed record VoiceTaskRow(Guid Id, string Status, string By, DateTime SpokenAt, int Seconds, string? Transcript, string? Title, DateOnly? DueOn,
    string? Url, string? Note);
public sealed record VoiceTasksView(bool Connected, IReadOnlyList<VoiceTaskRow> Items);

/// Day 32: the finance report and the voice notes on the Assistant page. Managers only, reading too: this is the owner's money
/// and the owner's voice. Claude's connector gets neither.
public static class FinanceEndpoints
{
    private const string ManagersOnly = "Only a workspace manager can see this.";

    public static void MapFinanceEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/assistant/finance", Get);
        w.MapPut("/assistant/finance", Save);
        w.MapPost("/assistant/finance/send", SendNow);
        w.MapGet("/assistant/voice", Voice);
    }

    /// From the Messaging service: shared key, not routed by the gateway.
    public static void MapVoiceTaskHook(this WebApplication app) => app.MapPost("/internal/assistant/voice", Hand).AllowAnonymous();

    private static bool May(WorkspaceAccess access) => access.CanManage && access.Via is null;

    private static Task<Workspace> Ws(CrmDb db, WorkspaceAccess access, CancellationToken ct) => db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);

    private static FinanceSettings View(Workspace ws) => new(ws.FinanceEnabled, ws.FinanceDay, ws.FinanceHour, ws.TimeZone);

    private static FinanceReportView View(FinanceReport r) =>
        new(r.WeekStart, r.Status.ToString(), r.Attempts, r.ClaimedAt, r.SentAt, r.By, r.Opening, r.Body, r.Result);

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, IBooks books, CancellationToken ct)
    {
        if (!May(access)) return CrmResults.Forbidden(ManagersOnly);
        var last = await db.FinanceReports.AsNoTracking().OrderByDescending(r => r.WeekStart).FirstOrDefaultAsync(ct);
        return Results.Ok(new FinanceView(books.Configured(access.Slug), View(await Ws(db, access, ct)), last is null ? null : View(last)));
    }

    private static async Task<IResult> Save(FinanceSettingsBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!May(access)) return CrmResults.Forbidden("Only a workspace manager can change the finance report.");
        if (req.Day is < 0 or > 6) return CrmResults.Invalid("day", "Choose a day of the week.");
        if (req.Hour is < FinanceRules.MinHour or > FinanceRules.MaxHour) return CrmResults.Invalid("hour", "Send the report between 5am and 8pm.");
        var ws = await Ws(db, access, ct);
        (ws.FinanceEnabled, ws.FinanceDay, ws.FinanceHour) = (req.Enabled ?? ws.FinanceEnabled, req.Day ?? ws.FinanceDay, req.Hour ?? ws.FinanceHour);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "FinanceReport", ws.Slug, $"{access.AuditTag} on={ws.FinanceEnabled} day={ws.FinanceDay} hour={ws.FinanceHour}");
        return Results.Ok(View(ws));
    }

    private static async Task<IResult> SendNow(CrmDb db, WorkspaceAccess access, IBooks books, FinanceService finance, ClaimsPrincipal user, IAuditLog audit,
        CancellationToken ct)
    {
        if (!May(access)) return CrmResults.Forbidden("Only a workspace manager can send the finance report.");
        if (!books.Configured(access.Slug)) return CrmResults.Conflict("No books are connected to this workspace.");
        var name = access.MemberId is { } m ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        var by = !string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team";
        var sent = await finance.SendNowAsync(await Ws(db, access, ct), by, ct);
        if (sent is null) return CrmResults.Conflict("The report is being sent right now.");
        await audit.WriteAsync("Send", "FinanceReport", sent.Id.ToString(), $"{access.AuditTag} {sent.Status}; {sent.Result}");
        return Results.Ok(View(sent));
    }

    private static async Task<IResult> Voice(CrmDb db, WorkspaceAccess access, ITaskBoard board, CancellationToken ct)
    {
        if (!May(access)) return CrmResults.Forbidden(ManagersOnly);
        var items = await db.VoiceTasks.AsNoTracking().OrderByDescending(v => v.SpokenAt).Take(10)
            .Select(v => new VoiceTaskRow(v.Id, v.Status.ToString(), v.By, v.SpokenAt, v.Seconds, v.Transcript, v.Title, v.DueOn, v.AsanaUrl, v.Note)).ToListAsync(ct);
        return Results.Ok(new VoiceTasksView(board.Workspace == access.Slug, items));
    }

    /// Added, Duplicate, or Off: then the Messaging service files it in the inbox as before.
    private static async Task<IResult> Hand(VoiceNote note, HttpRequest request, IConfiguration config, CrmDb db, WorkspaceAccess access, ITaskBoard board,
        VoiceTaskService voice, VoiceSignal signal, CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        if (string.IsNullOrWhiteSpace(note.ExternalId) || note.FileId is not { Length: > 0 and <= 300 }) return CrmResults.Invalid("fileId", "A message and a file are needed.");
        var ws = board.Workspace is { } slug ? await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Slug == slug, ct) : null;
        if (ws is null) return Results.Ok(new { outcome = "Off" });
        access.Set(ws, null, MemberRole.Manager);
        var added = await voice.SaveAsync(note, ct);
        if (added) signal.Poke();
        return Results.Ok(new { outcome = added ? "Added" : "Duplicate" });
    }
}
