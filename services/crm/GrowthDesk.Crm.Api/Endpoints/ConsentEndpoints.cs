using System.Security.Claims;
using System.Text.Json;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ChannelConsentView(string Channel, string Status, string? Source, DateTime? At, string? By,
    string SendNow, string SendReason, DateTime? NextSendAt);
public sealed record ConsentHistoryRow(long Id, string Channel, string Status, string Source, string? Evidence, DateTime At, string By);
public sealed record ConsentView(bool OptedOut, DateTime? OptedOutAt, string TimeZone, string ZoneFrom, string? ContactTimeZone,
    string LocalTime, int TextingStartHour, int TextingEndHour, bool InTextingHours,
    IReadOnlyList<ChannelConsentView> Channels, IReadOnlyList<ConsentHistoryRow> History);
public sealed record GrantBody(List<string>? Channels, string? Source, string? Evidence);
public sealed record OptOutBody(string? Channel, string? Source, string? Evidence);
public sealed record TimeZoneBody(string? TimeZone);
public sealed record NewMessage(string? Channel, string? Body);
public sealed record MessageRow(Guid Id, string Channel, string Body, string Status, DateTime NotBefore, DateTime CreatedAt,
    string CreatedBy, DateTime? DoneAt, string? Outcome, int Attempts);

/// Day 5 consent, time zone and the outbox, all per contact. A seat works on the contacts it can see;
/// only a manager can record consent again for someone who opted out, and only with evidence.
public static class ConsentEndpoints
{
    public static void MapConsentEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/contacts/{id:guid}/consent", Get);
        w.MapPost("/contacts/{id:guid}/consent", Grant);
        w.MapPost("/contacts/{id:guid}/opt-out", OptOut);
        w.MapPut("/contacts/{id:guid}/time-zone", SetTimeZone);
        w.MapGet("/contacts/{id:guid}/messages", Messages);
        w.MapPost("/contacts/{id:guid}/messages", Queue);
    }

    /// POST /api/hooks/{ws}/opt-out with an n8n/API source key: an inbound STOP (from Twilio, WhatsApp, Telegram
    /// or an unsubscribe link, relayed by n8n) opts the matching contacts out. Anything that isn't an opt-out
    /// keyword is answered 200 with matched=false and changes nothing.
    public static void MapConsentHooks(this WebApplication app) =>
        app.MapPost("/api/hooks/{ws}/opt-out", HookOptOut).AllowAnonymous();

    // ---- read ----

    private static async Task<IResult> Get(Guid id, CrmDb db, ConsentService consent, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return c is null ? CrmResults.NotFound("Contact") : Results.Ok(await ViewAsync(c, db, consent, clock, ct));
    }

    private static async Task<ConsentView> ViewAsync(Contact c, CrmDb db, ConsentService consent, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var latest = await consent.LatestAsync(c.Id, ct);
        var channels = new List<ChannelConsentView>();
        string zone = "UTC", from = "workspace";
        foreach (var ch in ConsentService.Channels)
        {
            var (decision, z, f) = await consent.CheckAsync(c, ch, now, ct);
            (zone, from) = (z, f);
            latest.TryGetValue(ch, out var r);
            channels.Add(new ChannelConsentView(ch.ToString(), r?.Status.ToString() ?? "None", r?.Source, r?.At, r?.By,
                decision.Verdict.ToString(), decision.Reason, decision.NotBeforeUtc));
        }
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == c.WorkspaceId, ct);
        var local = TimeZoneInfo.ConvertTimeFromUtc(now, ContactZones.FindOrUtc(zone));
        var history = await db.Consents.AsNoTracking().Where(x => x.ContactId == c.Id)
            .OrderByDescending(x => x.At).ThenByDescending(x => x.Id).Take(50)
            .Select(x => new ConsentHistoryRow(x.Id, x.Channel.ToString(), x.Status.ToString(), x.Source, x.Evidence, x.At, x.By))
            .ToListAsync(ct);
        return new ConsentView(c.OptedOutAt is not null, c.OptedOutAt, zone, from, c.TimeZone, local.ToString("yyyy-MM-ddTHH:mm"),
            ws.TextingStartHour, ws.TextingEndHour, SendPolicy.InWindow(local, ws.TextingStartHour, ws.TextingEndHour),
            channels, history);
    }

    // ---- change ----

    private static async Task<IResult> Grant(Guid id, GrantBody req, CrmDb db, WorkspaceAccess access, ConsentService consent,
        IAuditLog audit, ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");

        var channels = new List<ConsentChannel>();
        foreach (var name in req.Channels ?? [])
        {
            if (!Enum.TryParse<ConsentChannel>(name, true, out var ch) || !Enum.IsDefined(ch))
                return CrmResults.Invalid("channels", "Choose from Email, Sms, WhatsApp, Telegram and Call.");
            channels.Add(ch);
        }
        if (channels.Count == 0) return CrmResults.Invalid("channels", "Choose at least one channel.");
        var source = req.Source?.Trim() ?? "";
        if (source.Length is < 3 or > 80)
            return CrmResults.Invalid("source", "Say where the consent came from, in 3 to 80 characters (e.g. \"Verbal, on a call with Ben\").");
        if ((req.Evidence?.Trim().Length ?? 0) > 300) return CrmResults.Invalid("evidence", "Use up to 300 characters.");
        var missing = channels.Where(ch => ch != ConsentChannel.Telegram && !ConsentService.HasAddress(c, ch)).ToList();
        if (missing.Count > 0)
            return CrmResults.Invalid("channels", $"Add {(missing[0] == ConsentChannel.Email ? "an email address" : "a phone number")} before recording {SendPolicy.Name(missing[0])} consent.");
        if (c.OptedOutAt is not null)
        {
            if (!access.CanManage)
                return CrmResults.Forbidden("This person opted out. Only a workspace manager can record new consent for them.");
            if (string.IsNullOrWhiteSpace(req.Evidence))
                return CrmResults.Invalid("evidence", "They opted out before: say what shows they asked to hear from you again.");
        }

        consent.Grant(c, channels, source, req.Evidence, Who(user));
        c.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("ConsentGranted", "Contact", c.Id.ToString(),
            $"{access.AuditTag} {string.Join("+", channels)} from \"{source}\"");
        return Results.Ok(await ViewAsync(c, db, consent, clock, ct));
    }

    private static async Task<IResult> OptOut(Guid id, OptOutBody req, CrmDb db, WorkspaceAccess access, ConsentService consent,
        IAuditLog audit, ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");
        if (!Enum.TryParse<ConsentChannel>(req.Channel, true, out var ch) || !Enum.IsDefined(ch))
            return CrmResults.Invalid("channel", "Say which channel they opted out on: Email, Sms, WhatsApp, Telegram or Call.");
        var source = string.IsNullOrWhiteSpace(req.Source) ? $"Asked to stop ({SendPolicy.Name(ch)})" : req.Source.Trim();
        if (source.Length > 80 || (req.Evidence?.Trim().Length ?? 0) > 300)
            return CrmResults.Invalid("source", "Use up to 80 characters for the source and 300 for the evidence.");

        consent.OptOut(c, ch, source, req.Evidence, Who(user));
        c.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        var cancelled = await BlockWaitingAsync(db, c.Id, clock, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("OptOut", "Contact", c.Id.ToString(), $"{access.AuditTag} on {ch}; every channel withdrawn; {cancelled} waiting messages blocked");
        return Results.Ok(await ViewAsync(c, db, consent, clock, ct));
    }

    private static async Task<IResult> SetTimeZone(Guid id, TimeZoneBody req, CrmDb db, WorkspaceAccess access, ConsentService consent,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");
        var zone = string.IsNullOrWhiteSpace(req.TimeZone) ? null : req.TimeZone.Trim();
        if (zone is not null && !ContactZones.IsIana(zone))
            return CrmResults.Invalid("timeZone", "Use a time zone name such as Europe/London, Asia/Dubai or America/New_York.");

        c.TimeZone = zone;
        c.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Contact", c.Id.ToString(), $"{access.AuditTag} time zone {zone ?? "(guess)"}");
        return Results.Ok(await ViewAsync(c, db, consent, clock, ct));
    }

    // ---- outbox ----

    private static async Task<IResult> Messages(Guid id, CrmDb db, CancellationToken ct)
    {
        if (!await db.Contacts.AnyAsync(x => x.Id == id, ct)) return CrmResults.NotFound("Contact");
        return Results.Ok(await db.Outbound.AsNoTracking().Where(m => m.ContactId == id)
            .OrderByDescending(m => m.CreatedAt).Take(30)
            .Select(m => new MessageRow(m.Id, m.Channel.ToString(), m.Body, m.Status.ToString(), m.NotBefore, m.CreatedAt,
                m.CreatedBy, m.DoneAt, m.Outcome, m.Attempts))
            .ToListAsync(ct));
    }

    /// Queues a message through the consent and quiet-hours check. Blocked messages are kept (status Blocked,
    /// with the reason), so the contact's history shows what was refused and why.
    private static async Task<IResult> Queue(Guid id, NewMessage req, CrmDb db, WorkspaceAccess access, ConsentService consent,
        IAuditLog audit, ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");
        if (!Enum.TryParse<ConsentChannel>(req.Channel, true, out var ch) || !Enum.IsDefined(ch))
            return CrmResults.Invalid("channel", "Choose Email, Sms, WhatsApp, Telegram or Call.");
        var body = req.Body?.Trim() ?? "";
        if (body.Length is < 1 or > 1000) return CrmResults.Invalid("body", "Write a message of up to 1,000 characters.");

        var now = clock.GetUtcNow().UtcDateTime;
        var (decision, _, _) = await consent.CheckAsync(c, ch, now, ct);
        var m = new OutboundMessage
        {
            ContactId = c.Id, Channel = ch, Body = body, CreatedAt = now, CreatedBy = Who(user),
            Status = decision.Verdict switch
            {
                SendVerdict.Allowed => OutboundStatus.Queued,
                SendVerdict.Deferred => OutboundStatus.Deferred,
                _ => OutboundStatus.Blocked,
            },
            NotBefore = decision.NotBeforeUtc ?? now,
            Outcome = decision.Verdict == SendVerdict.Allowed ? null : decision.Reason.Length <= 200 ? decision.Reason : decision.Reason[..200],
            DoneAt = decision.Verdict == SendVerdict.Blocked ? now : null,
        };
        db.Outbound.Add(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Queue", "Message", m.Id.ToString(), $"{access.AuditTag} {ch} {m.Status}");
        return Results.Created($"/api/crm/w/{access.Slug}/contacts/{id}/messages",
            new MessageRow(m.Id, ch.ToString(), m.Body, m.Status.ToString(), m.NotBefore, m.CreatedAt, m.CreatedBy, m.DoneAt, m.Outcome, m.Attempts));
    }

    // ---- public opt-out hook ----

    private static async Task<IResult> HookOptOut(string ws, HttpRequest request, CrmDb db, WorkspaceAccess access, ConsentService consent,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var found = await IntakeEndpoints.FindSourceAsync(ws, request.Headers[IntakeEndpoints.KeyHeader].FirstOrDefault()
            ?? request.Query["key"].FirstOrDefault(), db, ct);
        if (found.Error is { } error) return error;
        var (workspace, source) = (found.Workspace!, found.Source!);
        if (!source.Active || source.Kind != IntakeKind.Api)
            return Results.Problem("Opt-outs are accepted only from an active n8n or API source.", statusCode: StatusCodes.Status403Forbidden);

        if (request.ContentLength > 16 * 1024)
            return Results.Problem("The payload is over 16 KB.", statusCode: StatusCodes.Status413PayloadTooLarge);
        JsonElement body;
        try
        {
            using var doc = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            body = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Results.Problem("The body is not valid JSON.", statusCode: StatusCodes.Status400BadRequest);
        }
        if (body.ValueKind != JsonValueKind.Object) return Results.Problem("Send a JSON object.", statusCode: StatusCodes.Status400BadRequest);

        var text = IntakeAdapters.Str(body, "text", "message", "body", "keyword");
        var email = IntakeService.CleanEmail(IntakeAdapters.Str(body, "email"));
        var phone = PhoneNumbers.Normalize(IntakeAdapters.Str(body, "phone", "from"), workspace.DefaultCountry);
        if (!ConsentKeywords.IsOptOut(text)) return Results.Ok(new { matched = false, optedOut = 0 });
        if (email is null && phone is null)
            return Results.Problem("Send the phone or email the message came from.", statusCode: StatusCodes.Status400BadRequest);
        var channelName = IntakeAdapters.Str(body, "channel");
        ConsentChannel channel;
        if (channelName is null) channel = phone is not null ? ConsentChannel.Sms : ConsentChannel.Email;
        else if (!Enum.TryParse(channelName, true, out channel) || !Enum.IsDefined(channel))
            return Results.Problem("channel must be Email, Sms, WhatsApp, Telegram or Call.", statusCode: StatusCodes.Status400BadRequest);

        access.Set(workspace, null, MemberRole.Manager);
        var contacts = await db.Contacts.Where(c => (email != null && c.Email == email) || (phone != null && c.Phone == phone)).ToListAsync(ct);
        foreach (var c in contacts)
        {
            consent.OptOut(c, channel, $"Replied \"{Cut(text!.Trim(), 20)}\" ({SendPolicy.Name(channel)})",
                IntakeAdapters.Str(body, "messageId", "message_id", "sid") is { } mid ? $"Message id {Cut(mid, 100)}" : null,
                $"Keyword via {source.Name}");
            c.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await BlockWaitingAsync(db, c.Id, clock, ct);
        }
        await db.SaveChangesAsync(ct);
        foreach (var c in contacts)
            await audit.WriteAsync("OptOut", "Contact", c.Id.ToString(), $"{access.AuditTag} keyword on {channel}",
                userId: "intake", userEmail: $"intake: {source.Name}");
        return Results.Ok(new { matched = true, optedOut = contacts.Count });
    }

    /// Messages still waiting for this contact are blocked straight away (the worker would block them anyway).
    private static async Task<int> BlockWaitingAsync(CrmDb db, Guid contactId, TimeProvider clock, CancellationToken ct)
    {
        var waiting = await db.Outbound.Where(m => m.ContactId == contactId
            && (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred)).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var m in waiting)
        {
            m.Status = OutboundStatus.Blocked;
            m.Outcome = "Not sent: the person opted out while it was waiting.";
            m.DoneAt = now;
        }
        return waiting.Count;
    }

    private static string Who(ClaimsPrincipal user) => user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "system";

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
