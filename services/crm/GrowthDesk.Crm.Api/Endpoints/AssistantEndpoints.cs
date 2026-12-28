using System.Security.Claims;
using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Kind is "booking" or "event". Reminder is "waits", "sent", "failed", "nowhere" or "off"; ReminderNote says how it went.
public sealed record AgendaRow(Guid Id, string Kind, string Title, DateTime StartsAt, int Minutes, string? Who, Guid? ContactId, string? Place,
    string? Notes, string By, bool CanChange, string Reminder, DateTime? RemindedAt, string? ReminderNote);
public sealed record AssistantSettings(bool BriefingEnabled, int BriefingHour, bool RemindersEnabled, int ReminderMinutes, string TimeZone);
public sealed record AssistantSettingsBody(bool? BriefingEnabled, int? BriefingHour, bool? RemindersEnabled, int? ReminderMinutes);
public sealed record BriefingNow(DateOnly Day, string Opening, IReadOnlyList<BriefingSection> Sections);
public sealed record BriefingView(DateOnly Day, string Status, int Attempts, DateTime ClaimedAt, DateTime? SentAt, string By, string Opening, string Body,
    string WrittenBy, string? Note, string Result);
/// Last is null for a seat: that briefing is about the whole workspace.
public sealed record AssistantView(AssistantSettings Settings, BriefingNow Now, BriefingView? Last, IReadOnlyList<AgendaRow> Agenda, int AgendaDays);
/// Date (yyyy-MM-dd) and Time (HH:mm) are the workspace's own time.
public sealed record EventBody(string? Title, string? Date, string? Time, int? Minutes, string? Place, string? Notes);

/// Day 31: the Assistant page. Managers change the settings and send the briefing; seats add events and change their own;
/// viewers read. No endpoint is open to Claude's connector for changes.
public static partial class AssistantEndpoints
{
    public const int AgendaDays = 14;

    public static void MapAssistantEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/assistant", Get);
        w.MapPut("/assistant/settings", SaveSettings);
        w.MapPost("/assistant/send", SendNow);
        w.MapPost("/events", Add);
        w.MapPut("/events/{id:guid}", Change);
        w.MapDelete("/events/{id:guid}", Remove);
    }

    private static Task<Workspace> Ws(CrmDb db, WorkspaceAccess access, CancellationToken ct) =>
        db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, BriefingService briefing, TimeProvider clock, CancellationToken ct)
    {
        var ws = await Ws(db, access, ct);
        var facts = await briefing.FactsAsync(ws, ct);
        var last = access.SeatMemberId is null
            ? await db.Briefings.AsNoTracking().OrderByDescending(b => b.Day).FirstOrDefaultAsync(ct) : null;
        return Results.Ok(new AssistantView(View(ws), new(facts.Day, BriefingRules.Opening(facts), BriefingRules.Sections(facts)),
            last is null ? null : View(last), await AgendaAsync(db, access, ws, clock, ct), AgendaDays));
    }

    private static AssistantSettings View(Workspace ws) =>
        new(ws.BriefingEnabled, ws.BriefingHour, ws.RemindersEnabled, ws.ReminderMinutes, ws.TimeZone);

    private static BriefingView View(Briefing b) => new(b.Day, b.Status.ToString(), b.Attempts, b.ClaimedAt, b.SentAt, b.By, b.Opening, b.Body, b.WrittenBy,
        b.Note, b.Result);

    /// What is going on now or starts within AgendaDays, bookings and team events together.
    private static async Task<List<AgendaRow>> AgendaAsync(CrmDb db, WorkspaceAccess access, Workspace ws, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var until = now.AddDays(AgendaDays);
        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Booked && b.StartsAt.AddMinutes(b.Minutes) > now && b.StartsAt <= until
                && db.Contacts.Any(c => c.Id == b.ContactId))
            .OrderBy(b => b.StartsAt).Take(100)
            .Select(b => new { b, Who = (b.Contact!.FirstName + " " + b.Contact.LastName).Trim() }).ToListAsync(ct);
        var events = await db.TeamEvents.AsNoTracking().Where(e => e.StartsAt.AddMinutes(e.Minutes) > now && e.StartsAt <= until)
            .OrderBy(e => e.StartsAt).Take(100).ToListAsync(ct);
        return bookings.Select(x => new AgendaRow(x.b.Id, "booking", x.b.Title, x.b.StartsAt, x.b.Minutes, x.Who, x.b.ContactId, null, x.b.Notes, x.b.By,
                false, State(ws, now, x.b.StartsAt, x.b.RemindedAt, x.b.ReminderTries, x.b.ReminderNote), x.b.RemindedAt, x.b.ReminderNote))
            .Concat(events.Select(e => Row(e, access, ws, now)))
            .OrderBy(r => r.StartsAt).ThenBy(r => r.Title, StringComparer.Ordinal).ToList();
    }

    private static AgendaRow Row(TeamEvent e, WorkspaceAccess access, Workspace ws, DateTime now) =>
        new(e.Id, "event", e.Title, e.StartsAt, e.Minutes, null, null, e.Place, e.Notes, e.By, MayChange(access, e),
            State(ws, now, e.StartsAt, e.RemindedAt, e.ReminderTries, e.ReminderNote), e.RemindedAt, e.ReminderNote);

    private static bool MayChange(WorkspaceAccess access, TeamEvent e) =>
        access.CanManage || (access.CanEdit && access.MemberId is not null && e.ByMemberId == access.MemberId);

    internal static string State(Workspace ws, DateTime now, DateTime startsAt, DateTime? remindedAt, int tries, string? note)
    {
        if (remindedAt is not null) return note?.Contains(": Sent", StringComparison.Ordinal) == true ? "sent" : "nowhere";
        if (tries >= ReminderRules.MaxTries || (tries > 0 && startsAt <= now)) return "failed";
        return ws.RemindersEnabled && startsAt > now ? "waits" : "off";
    }

    private static async Task<IResult> SaveSettings(AssistantSettingsBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the assistant.");
        if (req.BriefingHour is < BriefingRules.MinHour or > BriefingRules.MaxHour)
            return CrmResults.Invalid("briefingHour", "Send the briefing between 5am and 12pm.");
        if (req.ReminderMinutes is { } m && !ReminderRules.MinuteChoices.Contains(m))
            return CrmResults.Invalid("reminderMinutes", $"Choose {string.Join(", ", ReminderRules.MinuteChoices)} minutes.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        ws.BriefingEnabled = req.BriefingEnabled ?? ws.BriefingEnabled;
        ws.BriefingHour = req.BriefingHour ?? ws.BriefingHour;
        ws.RemindersEnabled = req.RemindersEnabled ?? ws.RemindersEnabled;
        ws.ReminderMinutes = req.ReminderMinutes ?? ws.ReminderMinutes;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Assistant", ws.Slug,
            $"{access.AuditTag} briefing={ws.BriefingEnabled} at {ws.BriefingHour}; reminders={ws.RemindersEnabled} {ws.ReminderMinutes} min");
        return Results.Ok(View(ws));
    }

    private static async Task<IResult> SendNow(CrmDb db, WorkspaceAccess access, BriefingService briefing, ClaimsPrincipal user, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can send the briefing.");
        var sent = await briefing.SendNowAsync(await Ws(db, access, ct), await WhoAsync(db, access, user, ct), ct);
        if (sent is null) return CrmResults.Conflict("Today's briefing is being sent right now.");
        await audit.WriteAsync("Send", "Briefing", sent.Id.ToString(), $"{access.AuditTag} {sent.Status}; {sent.Result}");
        return Results.Ok(View(sent));
    }

    // ---- team events ----

    private static async Task<IResult> Add(EventBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, TimeProvider clock,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var ws = await Ws(db, access, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var e = new TeamEvent { By = InboxText.Cut(await WhoAsync(db, access, user, ct), 80), ByMemberId = access.MemberId, CreatedAt = now };
        if (Fill(e, req, ws, now) is { } problem) return problem;
        db.TeamEvents.Add(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "TeamEvent", e.Id.ToString(), $"{access.AuditTag} {e.StartsAt:u}");
        return Results.Ok(Row(e, access, ws, now));
    }

    private static async Task<IResult> Change(Guid id, EventBody req, CrmDb db, WorkspaceAccess access, TimeProvider clock, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var e = await db.TeamEvents.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return CrmResults.NotFound("Event");
        if (!MayChange(access, e)) return CrmResults.Forbidden("Only the person who added it, or a manager, can change this event.");
        var ws = await Ws(db, access, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (Fill(e, req, ws, now) is { } problem) return problem;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "TeamEvent", id.ToString(), $"{access.AuditTag} {e.StartsAt:u}");
        return Results.Ok(Row(e, access, ws, now));
    }

    private static async Task<IResult> Remove(Guid id, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var e = await db.TeamEvents.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return CrmResults.NotFound("Event");
        if (!MayChange(access, e)) return CrmResults.Forbidden("Only the person who added it, or a manager, can delete this event.");
        db.TeamEvents.Remove(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Delete", "TeamEvent", id.ToString(), access.AuditTag);
        return Results.NoContent();
    }

    /// Null when the event is good. A new start time gets its own reminder.
    private static IResult? Fill(TeamEvent e, EventBody req, Workspace ws, DateTime now)
    {
        var title = Spaces().Replace(req.Title ?? "", " ").Trim();
        var place = InboxText.CutOrNull(req.Place?.Trim(), 200);
        var notes = req.Notes?.Trim();
        var problems = new Dictionary<string, string[]>();
        if (title.Length is < 1 or > 120) problems["title"] = ["Say what it is, in up to 120 characters."];
        if (notes is { Length: > 500 }) problems["notes"] = ["Use up to 500 characters."];
        if (req.Minutes is < 5 or > 1440) problems["minutes"] = ["An event takes 5 minutes to 24 hours."];
        var (start, problem) = ReminderRules.Start(ws, req.Date, req.Time, now);
        if (problem is not null) problems["time"] = [problem];
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        if (e.StartsAt != start) (e.RemindedAt, e.ReminderClaimedAt, e.ReminderTries, e.ReminderNote) = (null, null, 0, null);
        (e.Title, e.StartsAt, e.Minutes) = (title, start, req.Minutes ?? 30);
        (e.Place, e.Notes) = (string.IsNullOrEmpty(place) ? null : place, string.IsNullOrEmpty(notes) ? null : notes);
        return null;
    }

    private static async Task<string> WhoAsync(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m
            ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        return !string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team";
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
