using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// What the ElevenLabs agent's tools send. agent_id and conversation_id come from the agent's system variables; the
/// rest is what the caller said. The names are the tools' parameter names.
public sealed record VoiceToolRequest(
    [property: JsonPropertyName("agent_id")] string? AgentId,
    [property: JsonPropertyName("conversation_id")] string? ConversationId,
    [property: JsonPropertyName("phone")] string? Phone,
    [property: JsonPropertyName("day")] string? Day,
    [property: JsonPropertyName("part_of_day")] string? PartOfDay,
    [property: JsonPropertyName("slot_id")] string? SlotId,
    [property: JsonPropertyName("first_name")] string? FirstName,
    [property: JsonPropertyName("last_name")] string? LastName,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("booking_id")] string? BookingId);

public sealed record VoiceSlot([property: JsonPropertyName("slot_id")] string SlotId, [property: JsonPropertyName("when")] string When);
public sealed record VoiceBooking([property: JsonPropertyName("booking_id")] string BookingId,
    [property: JsonPropertyName("title")] string Title, [property: JsonPropertyName("when")] string When);

/// Every tool answers 200 with ok and say (the sentence for the agent to pass on), so the agent can always carry on.
public sealed record VoiceToolResult(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("say")] string Say,
    [property: JsonPropertyName("known_caller")] bool? KnownCaller = null,
    [property: JsonPropertyName("first_name")] string? FirstName = null,
    [property: JsonPropertyName("slots")] IReadOnlyList<VoiceSlot>? Slots = null,
    [property: JsonPropertyName("bookings")] IReadOnlyList<VoiceBooking>? Bookings = null,
    [property: JsonPropertyName("booking_id")] string? BookingId = null);

public sealed record BookingSettingsView(bool Enabled, string AgentId, string Title, string DefaultTitle, int Minutes, int[] Days,
    int StartHour, int EndHour, int NoticeHours, string TimeZone, bool ToolKeySet, string HookPath, int UpcomingCount, int ByVoiceLast7Days);
public sealed record BookingSettingsBody(bool? Enabled, string? AgentId, string? Title, int? Minutes, int[]? Days, int? StartHour,
    int? EndHour, int? NoticeHours);
public sealed record BookingRow(Guid Id, Guid ContactId, string ContactName, string? Phone, string Title, DateTime StartsAt, int Minutes,
    string Status, string By, string? Notes, string? TextStatus, DateTime CreatedAt, DateTime? CancelledAt, string? CancelledBy);
public sealed record SlotRow(DateTime Start, string When);
public sealed record NewBookingBody(DateTime? Start, string? FirstName, string? LastName, string? Phone, string? Email, string? Notes);
public sealed record BookingDone(string Say, BookingRow? Booking);

/// Day 13: the voice booking agent and the booking diary.
/// Public: /api/hooks/voice/{caller|slots|book|cancel}, the ElevenLabs agent's server tools. No sign-in: the
/// X-Voice-Key header (an ElevenLabs workspace secret, Voice:ToolKey here) is the credential, and agent_id picks the
/// workspace whose voice agent it is. The team: settings, the calendar, free slots, add and cancel.
public static partial class BookingEndpoints
{
    public const string KeyHeader = "X-Voice-Key";
    public const string KeyConfig = "Voice:ToolKey";
    public const string HookPath = "/api/hooks/voice";

    public static void MapVoiceHooks(this WebApplication app)
    {
        app.MapPost($"{HookPath}/caller", Caller).AllowAnonymous();
        app.MapPost($"{HookPath}/slots", Slots).AllowAnonymous();
        app.MapPost($"{HookPath}/book", Book).AllowAnonymous();
        app.MapPost($"{HookPath}/cancel", Cancel).AllowAnonymous();
    }

    public static void MapBookingEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/bookings/settings", GetSettings);
        w.MapPut("/bookings/settings", SaveSettings);
        w.MapGet("/bookings", List);
        w.MapGet("/bookings/slots", FreeSlots);
        w.MapPost("/bookings", Add);
        w.MapPost("/bookings/{id:guid}/cancel", CancelOne);
        w.MapGet("/contacts/{id:guid}/bookings", ForContact);
    }

    // ---- the voice agent's tools ----

    private static bool KeyMatches(HttpRequest request, string? configured)
    {
        if (configured is not { Length: >= 16 }) return false;   // no key set: every call is refused
        var given = request.Headers[KeyHeader].FirstOrDefault();
        return !string.IsNullOrEmpty(given)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(configured));
    }

    private static readonly VoiceToolResult Unavailable =
        new(false, "Sorry, I can't reach the booking diary right now. Please call back a little later, or I can ask the team to call you.");

    /// The workspace whose voice agent this is, made current for the request; null (and Unavailable) when none.
    private static async Task<(Workspace? Ws, IResult? Stop)> AgentAsync(VoiceToolRequest? req, HttpRequest request, IConfiguration config,
        CrmDb db, WorkspaceAccess access, ILogger log, CancellationToken ct)
    {
        if (!KeyMatches(request, config[KeyConfig]))
            return (null, Results.Problem("This endpoint is for the GrowthDesk voice agent only.", statusCode: StatusCodes.Status401Unauthorized));
        var agent = req?.AgentId?.Trim();
        var ws = string.IsNullOrEmpty(agent) ? null
            : await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.VoiceAgentId == agent && w.VoiceEnabled, ct);
        if (ws is null)
        {
            log.LogWarning("Voice tool call from agent {Agent}: no workspace has it switched on", agent ?? "(none)");
            return (null, Results.Ok(Unavailable));
        }
        access.Set(ws, null, MemberRole.Manager);
        return (ws, null);
    }

    private static async Task<IResult> Caller(VoiceToolRequest req, HttpRequest request, IConfiguration config, CrmDb db,
        WorkspaceAccess access, BookingService bookings, ILogger<BookingService> log, CancellationToken ct)
    {
        var (ws, stop) = await AgentAsync(req, request, config, db, access, log, ct);
        if (ws is null) return stop!;
        var caller = await bookings.CallerAsync(ws, req.Phone, ct);
        var list = caller.Upcoming.Select(b => new VoiceBooking(b.Id.ToString(), b.Title, BookingRules.Speak(ws, b.StartsAt))).ToList();
        var say = !caller.Known
            ? "This is a new caller: there is nothing on file for that number."
            : $"This is {caller.FirstName ?? "a caller we know"}." + (list.Count == 0 ? " They have no upcoming bookings."
                : " Upcoming: " + string.Join("; ", list.Select(b => $"{b.Title} on {b.When}")) + ".");
        return Results.Ok(new VoiceToolResult(true, say, caller.Known, caller.FirstName, Bookings: list));
    }

    private static async Task<IResult> Slots(VoiceToolRequest req, HttpRequest request, IConfiguration config, CrmDb db,
        WorkspaceAccess access, BookingService bookings, TimeProvider clock, ILogger<BookingService> log, CancellationToken ct)
    {
        var (ws, stop) = await AgentAsync(req, request, config, db, access, log, ct);
        if (ws is null) return stop!;
        var today = BookingRules.Today(ws, clock.GetUtcNow().UtcDateTime);
        var (day, understood) = BookingRules.ParseDay(req.Day, today);
        if (!understood)
            return Results.Ok(new VoiceToolResult(false, "I didn't catch the day. Which day would suit you, for example tomorrow or next Tuesday?"));
        var slots = await bookings.FreeAsync(ws, day, req.PartOfDay, day is null ? 4 : 5, ct);
        if (slots.Count == 0)
        {
            var next = await bookings.FreeAsync(ws, null, null, 3, ct);
            var asked = day is { } d ? d.ToDateTime(TimeOnly.MinValue).ToString("dddd d MMMM", System.Globalization.CultureInfo.InvariantCulture) : "then";
            return Results.Ok(new VoiceToolResult(false, next.Count == 0
                    ? "Sorry, the diary is full for the next three weeks. I can ask the team to call you."
                    : $"Sorry, there's nothing free on {asked}{(string.IsNullOrWhiteSpace(req.PartOfDay) ? "" : $" in the {req.PartOfDay.Trim()}")}. " +
                      $"The nearest free times are {BookingRules.SpeakList(next)}",
                Slots: next.Select(s => new VoiceSlot(BookingRules.SlotId(s.StartUtc), s.When)).ToList()));
        }
        return Results.Ok(new VoiceToolResult(true, $"Free times: {BookingRules.SpeakList(slots)}",
            Slots: slots.Select(s => new VoiceSlot(BookingRules.SlotId(s.StartUtc), s.When)).ToList()));
    }

    private static async Task<IResult> Book(VoiceToolRequest req, HttpRequest request, IConfiguration config, CrmDb db,
        WorkspaceAccess access, BookingService bookings, ILogger<BookingService> log, CancellationToken ct)
    {
        var (ws, stop) = await AgentAsync(req, request, config, db, access, log, ct);
        if (ws is null) return stop!;
        if (BookingRules.ParseSlotId(req.SlotId) is not { } start)
            return Results.Ok(new VoiceToolResult(false, "I need to pick one of the free times first. Shall I check what's free?"));
        if (string.IsNullOrWhiteSpace(req.FirstName))
            return Results.Ok(new VoiceToolResult(false, "I need the caller's name for the booking. Could you ask for it?"));
        var r = await bookings.BookAsync(ws, new BookRequest(start, req.FirstName, req.LastName, req.Phone, req.Email, req.Notes),
            BookingRules.VoiceBy, req.ConversationId, ct);
        return Results.Ok(new VoiceToolResult(r.Ok, r.Say, BookingId: r.Booking?.Id.ToString()));
    }

    private static async Task<IResult> Cancel(VoiceToolRequest req, HttpRequest request, IConfiguration config, CrmDb db,
        WorkspaceAccess access, BookingService bookings, ILogger<BookingService> log, CancellationToken ct)
    {
        var (ws, stop) = await AgentAsync(req, request, config, db, access, log, ct);
        if (ws is null) return stop!;
        Guid? id = Guid.TryParse(req.BookingId, out var g) ? g : null;
        var r = await bookings.CancelForCallerAsync(ws, req.Phone, id, req.ConversationId, ct);
        return Results.Ok(new VoiceToolResult(r.Ok, r.Say, BookingId: r.Booking?.Id.ToString()));
    }

    // ---- the team ----

    private static async Task<IResult> GetSettings(CrmDb db, WorkspaceAccess access, IConfiguration config, TimeProvider clock,
        CancellationToken ct) => Results.Ok(await SettingsAsync(db, access, config, clock, ct));

    private static async Task<BookingSettingsView> SettingsAsync(CrmDb db, WorkspaceAccess access, IConfiguration config, TimeProvider clock,
        CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var upcoming = await db.Bookings.AsNoTracking().CountAsync(b => b.Status == BookingStatus.Booked && b.StartsAt > now, ct);
        var byVoice = await db.Bookings.AsNoTracking().CountAsync(b => b.By == BookingRules.VoiceBy && b.CreatedAt > now.AddDays(-7), ct);
        return new BookingSettingsView(ws.VoiceEnabled, ws.VoiceAgentId, ws.BookingTitle, BookingRules.DefaultTitle, ws.BookingMinutes,
            BookingRules.DaysList(ws.BookingDays), ws.BookingStartHour, ws.BookingEndHour, ws.BookingNoticeHours, ws.TimeZone,
            config[KeyConfig] is { Length: >= 16 }, HookPath, upcoming, byVoice);
    }

    private static async Task<IResult> SaveSettings(BookingSettingsBody req, CrmDb db, WorkspaceAccess access, IConfiguration config,
        TimeProvider clock, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the voice agent and booking hours.");
        var ws = await db.Workspaces.SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var problems = new Dictionary<string, string[]>();
        var agent = req.AgentId?.Trim();
        if (agent is { Length: > 0 } && !AgentIdShape().IsMatch(agent))
            problems["agentId"] = ["Paste the agent ID from ElevenLabs: it starts with agent_."];
        else if (agent is { Length: > 0 } && await db.Workspaces.AnyAsync(w => w.VoiceAgentId == agent && w.Id != ws.Id, ct))
            problems["agentId"] = ["Another workspace uses this agent."];
        var title = req.Title is null ? null : Regex.Replace(req.Title, @"\s+", " ").Trim();
        if (title is { Length: > BookingRules.MaxTitle }) problems["title"] = [$"Keep the name to {BookingRules.MaxTitle} characters."];
        if (req.Minutes is { } m && !BookingRules.MinuteChoices.Contains(m))
            problems["minutes"] = [$"Choose {string.Join(", ", BookingRules.MinuteChoices)} minutes."];
        var start = req.StartHour ?? ws.BookingStartHour;
        var end = req.EndHour ?? ws.BookingEndHour;
        if (start is < 0 or > 23 || end is < 1 or > 24 || end <= start) problems["endHour"] = ["The day must end after it starts (hours 0 to 24)."];
        else if ((end - start) * 60 < (req.Minutes ?? ws.BookingMinutes)) problems["endHour"] = ["The day is shorter than one booking."];
        if (req.Days is { } days && (days.Length == 0 || days.Any(d => d is < 0 or > 6))) problems["days"] = ["Choose at least one day."];
        if (req.NoticeHours is < 0 or > 72) problems["noticeHours"] = ["Notice is 0 to 72 hours."];
        var enabled = req.Enabled ?? ws.VoiceEnabled;
        if (enabled && (agent ?? ws.VoiceAgentId).Length == 0) problems["agentId"] = ["Add the agent ID before switching the voice agent on."];
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        if (agent is not null) ws.VoiceAgentId = agent;
        if (title is not null) ws.BookingTitle = title;
        if (req.Minutes is { } minutes) ws.BookingMinutes = minutes;
        if (req.Days is { } d2) ws.BookingDays = BookingRules.DaysMask(d2);
        ws.BookingStartHour = start;
        ws.BookingEndHour = end;
        if (req.NoticeHours is { } n) ws.BookingNoticeHours = n;
        ws.VoiceEnabled = enabled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Bookings", ws.Slug,
            $"{access.AuditTag} voice={ws.VoiceEnabled} {ws.BookingMinutes}min days={ws.BookingDays} {ws.BookingStartHour}-{ws.BookingEndHour}");
        return Results.Ok(await SettingsAsync(db, access, config, clock, ct));
    }

    /// The calendar: bookings starting in [from, from + days), in the workspace's own days. Through the contacts
    /// query, so a seat sees the bookings of its own contacts.
    private static async Task<IResult> List(CrmDb db, WorkspaceAccess access, TimeProvider clock, string? from, int? days, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var zone = BookingRules.Zone(ws);
        var first = DateOnly.TryParseExact(from, "yyyy-MM-dd", out var f) ? f : BookingRules.Today(ws, clock.GetUtcNow().UtcDateTime);
        var span = Math.Clamp(days ?? 7, 1, 31);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(first.ToDateTime(TimeOnly.MinValue), zone);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(first.AddDays(span).ToDateTime(TimeOnly.MinValue), zone);
        var rows = await Rows(db, db.Bookings.AsNoTracking().Where(b => b.StartsAt >= startUtc && b.StartsAt < endUtc), ct);
        return Results.Ok(rows);
    }

    private static async Task<List<BookingRow>> Rows(CrmDb db, IQueryable<Booking> q, CancellationToken ct)
    {
        var list = await q.Where(b => db.Contacts.Any(c => c.Id == b.ContactId)).OrderBy(b => b.StartsAt).Take(500)
            .Select(b => new
            {
                b, Name = (b.Contact!.FirstName + " " + b.Contact.LastName).Trim(), b.Contact.Phone,
                Text = db.Outbound.Where(o => o.Id == b.OutboundId).Select(o => (OutboundStatus?)o.Status).FirstOrDefault(),
            }).ToListAsync(ct);
        return list.Select(x => new BookingRow(x.b.Id, x.b.ContactId, x.Name, x.Phone, x.b.Title, x.b.StartsAt, x.b.Minutes,
            x.b.Status.ToString(), x.b.By, x.b.Notes, x.Text?.ToString(), x.b.CreatedAt, x.b.CancelledAt, x.b.CancelledBy)).ToList();
    }

    private static async Task<IResult> FreeSlots(CrmDb db, WorkspaceAccess access, BookingService bookings, TimeProvider clock, string? day,
        string? part, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var (d, understood) = BookingRules.ParseDay(day, BookingRules.Today(ws, clock.GetUtcNow().UtcDateTime));
        if (!understood) return CrmResults.Invalid("day", "Give a date like 2026-12-17, or a day like tomorrow.");
        var slots = await bookings.FreeAsync(ws, d, part, d is null ? 12 : 24, ct);
        return Results.Ok(slots.Select(s => new SlotRow(s.StartUtc, s.When)).ToList());
    }

    private static async Task<IResult> Add(NewBookingBody req, CrmDb db, WorkspaceAccess access, BookingService bookings,
        ClaimsPrincipal user, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Viewers can look at bookings but not make them.");
        if (req.Start is not { } start) return CrmResults.Invalid("start", "Pick a free time.");
        if (string.IsNullOrWhiteSpace(req.FirstName)) return CrmResults.Invalid("firstName", "Enter the person's first name.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var by = await WhoAsync(db, access, user, ct);
        var r = await bookings.BookAsync(ws, new BookRequest(start.ToUniversalTime(), req.FirstName, req.LastName, req.Phone, req.Email, req.Notes),
            by, null, ct);
        if (!r.Ok) return Results.Problem(r.Say, statusCode: StatusCodes.Status409Conflict);
        await audit.WriteAsync("Create", "Booking", r.Booking!.Id.ToString(), $"{access.AuditTag} {r.Booking.StartsAt:u}");
        var row = (await Rows(db, db.Bookings.AsNoTracking().Where(b => b.Id == r.Booking.Id), ct)).SingleOrDefault();
        return Results.Ok(new BookingDone(r.Say, row));
    }

    private static async Task<IResult> CancelOne(Guid id, CrmDb db, WorkspaceAccess access, BookingService bookings, ClaimsPrincipal user,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Viewers can look at bookings but not cancel them.");
        var booking = await db.Bookings.Include(b => b.Contact).FirstOrDefaultAsync(b => b.Id == id, ct);
        // through the contacts query: a seat can cancel only its own contacts' bookings
        if (booking is null || !await db.Contacts.AnyAsync(c => c.Id == booking.ContactId, ct)) return CrmResults.NotFound("Booking");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var r = await bookings.CancelAsync(ws, booking, booking.Contact!, await WhoAsync(db, access, user, ct), null, ct);
        if (!r.Ok) return CrmResults.Conflict(r.Say);
        await audit.WriteAsync("Cancel", "Booking", id.ToString(), access.AuditTag);
        var row = (await Rows(db, db.Bookings.AsNoTracking().Where(b => b.Id == id), ct)).SingleOrDefault();
        return Results.Ok(new BookingDone(r.Say, row));
    }

    private static async Task<IResult> ForContact(Guid id, CrmDb db, CancellationToken ct)
    {
        if (!await db.Contacts.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Contact");
        var rows = await Rows(db, db.Bookings.AsNoTracking().Where(b => b.ContactId == id), ct);
        return Results.Ok(rows.OrderByDescending(b => b.StartsAt).Take(20).ToList());
    }

    private static async Task<string> WhoAsync(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m
            ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        return string.IsNullOrWhiteSpace(name) ? user.FindFirstValue("email") ?? "The team" : name;
    }

    [GeneratedRegex(@"^agent_[A-Za-z0-9]{8,60}$")] private static partial Regex AgentIdShape();
}
