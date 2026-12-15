using System.Security.Cryptography;
using System.Text;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ChatStartBody(string? Key, string? Name, string? Email);
public sealed record ChatStarted(string Token, string Workspace, string Greeting);
public sealed record ChatSay(string? Text);
public sealed record ChatLine(Guid Id, string From, string? By, string Text, DateTime At);

/// Day 6 endpoints the outside world calls without a sign-in:
/// - /internal/inbox/... from the Messaging service (shared key, not routed by the gateway): every webhook,
///   IMAP mail and delivery receipt arrives here in one shape;
/// - /api/hooks/{ws}/chat/... from the website chat widget (the widget key opens a session; the session token
///   then reads and writes only that visitor's chat).
public static class InboxHooks
{
    public const string SessionHeader = "X-Chat-Session";

    public static void MapInboxHooks(this WebApplication app)
    {
        app.MapPost("/internal/inbox/inbound", Inbound).AllowAnonymous();
        app.MapPost("/internal/inbox/status", Status).AllowAnonymous();
        app.MapPost("/api/hooks/{ws}/chat/sessions", StartChat).AllowAnonymous();
        app.MapPost("/api/hooks/{ws}/chat/messages", Say).AllowAnonymous();
        app.MapGet("/api/hooks/{ws}/chat/messages", Read).AllowAnonymous();
    }

    // ---- from the Messaging service ----

    /// Finds the workspace by the business address the message came in on (inbox_channels), then files it.
    private static async Task<IResult> Inbound(InboundMessage m, HttpRequest request, IConfiguration config, CrmDb db,
        WorkspaceAccess access, InboxService inbox, ILogger<InboxService> log, CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        if (!ChannelMap.TryParse(m.Channel, out var channel)) return CrmResults.Invalid("channel", "Unknown channel.");
        var account = channel == MessageChannel.Email ? m.Account?.Trim().ToLowerInvariant() : m.Account?.Trim();
        var home = account is null ? null : await db.InboxChannels.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Channel == channel && c.Address == account && c.Active, ct);
        if (home is null)
        {
            log.LogWarning("Inbox: no workspace has an active {Channel} channel with address {Account}; message not filed", channel, account);
            return Results.Ok(new InboundResult("Ignored", $"No workspace uses this {ChannelMap.Name(channel)} address."));
        }
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == home.WorkspaceId, ct);
        access.Set(ws, null, MemberRole.Manager);
        return Results.Ok(await inbox.ReceiveAsync(ws, m, null, ct));
    }

    /// A delivery receipt. The provider's message id is unique per channel, so it finds the workspace too.
    private static async Task<IResult> Status(StatusUpdate u, HttpRequest request, IConfiguration config, CrmDb db,
        WorkspaceAccess access, InboxService inbox, CancellationToken ct)
    {
        if (!InternalKey.Matches(request, config[InternalKey.ConfigKey])) return InternalKey.Refused();
        if (!ChannelMap.TryParse(u.Channel, out var channel) || string.IsNullOrWhiteSpace(u.ExternalId)
            || !Enum.TryParse<MessageStatus>(u.Status, true, out var status)
            || status is not (MessageStatus.Sent or MessageStatus.Delivered or MessageStatus.Read or MessageStatus.Failed))
            return CrmResults.Invalid("status", "Send channel, externalId and a status of Sent, Delivered, Read or Failed.");
        var found = await db.InboxMessages.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Channel == channel && x.ExternalId == u.ExternalId).Select(x => new { x.Id, x.WorkspaceId }).FirstOrDefaultAsync(ct);
        if (found is null) return Results.Ok(new { updated = false, reason = "No message with that id (a dry run, or not ours)." });
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == found.WorkspaceId, ct);
        access.Set(ws, null, MemberRole.Manager);
        var message = await db.InboxMessages.SingleAsync(x => x.Id == found.Id, ct);
        return Results.Ok(new { updated = await inbox.ApplyStatusAsync(message, status, u.Detail, ct) });
    }

    // ---- website chat widget ----

    /// Opens a chat for a visitor. The widget key is public (it sits in the website's HTML); what it gets back is a
    /// session token that only reads this visitor's own chat, from now on.
    private static async Task<IResult> StartChat(string ws, ChatStartBody req, CrmDb db, WorkspaceAccess access, TimeProvider clock,
        CancellationToken ct)
    {
        var (workspace, channel) = await FindWidgetAsync(ws, req.Key, db, ct);
        if (workspace is null || channel is null) return Results.Problem("Chat is not available here.", statusCode: StatusCodes.Status404NotFound);
        var name = req.Name?.Trim();
        if (name is { Length: > 80 }) return CrmResults.Invalid("name", "Use up to 80 characters.");
        string? email = null;
        if (!string.IsNullOrWhiteSpace(req.Email) && (email = IntakeService.CleanEmail(req.Email)) is null)
            return CrmResults.Invalid("email", "That doesn't look like an email address.");

        access.Set(workspace, null, MemberRole.Manager);
        var token = "wcs_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = clock.GetUtcNow().UtcDateTime;
        db.ChatSessions.Add(new ChatSession
        {
            ChannelId = channel.Id, TokenHash = Hash(token), VisitorName = string.IsNullOrEmpty(name) ? null : name,
            VisitorEmail = email, CreatedAt = now, LastSeenAt = now,
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ChatStarted(token, workspace.Name,
            $"Hi{(string.IsNullOrEmpty(name) ? "" : " " + name.Split(' ')[0])}! Ask us anything: the {workspace.Name} team usually replies within a few minutes."));
    }

    private static async Task<IResult> Say(string ws, ChatSay req, HttpRequest request, CrmDb db, WorkspaceAccess access,
        InboxService inbox, TimeProvider clock, CancellationToken ct)
    {
        var (workspace, session) = await FindSessionAsync(ws, request, db, access, ct);
        if (workspace is null || session is null) return Expired();
        var text = req.Text?.Trim() ?? "";
        if (text.Length is < 1 or > 1000) return CrmResults.Invalid("text", "Write a message of up to 1,000 characters.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (session.ContactId is { } cid && await db.InboxMessages.CountAsync(m => m.ContactId == cid
                && m.Channel == MessageChannel.WebChat && m.Direction == MessageDirection.In && m.At > now.AddMinutes(-5), ct) >= 20)
            return Results.Problem("Please wait a moment before sending more.", statusCode: StatusCodes.Status429TooManyRequests);

        var known = session.ContactId is { } id ? await db.Contacts.FirstOrDefaultAsync(c => c.Id == id, ct) : null;
        var result = await inbox.ReceiveAsync(workspace, new InboundMessage(nameof(MessageChannel.WebChat), null,
            session.VisitorEmail ?? InboxService.ChatVisitorPrefix + session.Id, session.VisitorName, null, text, null, now, null), known, ct);
        if (result.ContactId is null) return Results.Problem(result.Reason, statusCode: StatusCodes.Status400BadRequest);
        session.ContactId = result.ContactId;
        session.LastSeenAt = now;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { id = result.MessageId, at = now });
    }

    /// The visitor's chat since they opened it: their messages and the team's web chat replies. Replies are marked
    /// Delivered the first time the widget fetches them.
    private static async Task<IResult> Read(string ws, DateTime? after, HttpRequest request, CrmDb db, WorkspaceAccess access,
        TimeProvider clock, CancellationToken ct)
    {
        var (workspace, session) = await FindSessionAsync(ws, request, db, access, ct);
        if (workspace is null || session is null) return Expired();
        var now = clock.GetUtcNow().UtcDateTime;
        session.LastSeenAt = now;
        if (session.ContactId is not { } contactId)
        {
            await db.SaveChangesAsync(ct);
            return Results.Ok(Array.Empty<ChatLine>());
        }
        var since = after is { } a && a.ToUniversalTime() > session.CreatedAt ? a.ToUniversalTime() : session.CreatedAt;
        var messages = await db.InboxMessages
            .Where(m => m.ContactId == contactId && m.Channel == MessageChannel.WebChat && m.At > since
                && m.Status != MessageStatus.Blocked)
            .OrderBy(m => m.At).Take(100).ToListAsync(ct);
        foreach (var m in messages.Where(m => m.Direction == MessageDirection.Out && m.Status == MessageStatus.Sent))
        {
            m.Status = MessageStatus.Delivered;
            m.StatusAt = now;
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(messages.Select(m => new ChatLine(m.Id, m.Direction == MessageDirection.In ? "visitor" : "team",
            m.Direction == MessageDirection.In ? null : m.By.Split(' ')[0], m.Body, m.At)).ToList());
    }

    private static async Task<(Workspace?, InboxChannel?)> FindWidgetAsync(string ws, string? key, CrmDb db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return (null, null);
        var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Slug == ws.ToLower(), ct);
        if (workspace is null) return (null, null);
        var channel = await db.InboxChannels.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(c =>
            c.WorkspaceId == workspace.Id && c.Channel == MessageChannel.WebChat && c.Address == key.Trim() && c.Active, ct);
        return (workspace, channel);
    }

    private static async Task<(Workspace?, ChatSession?)> FindSessionAsync(string ws, HttpRequest request, CrmDb db,
        WorkspaceAccess access, CancellationToken ct)
    {
        var token = request.Headers[SessionHeader].FirstOrDefault();
        if (string.IsNullOrEmpty(token) || token.Length > 100) return (null, null);
        var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Slug == ws.ToLower(), ct);
        if (workspace is null) return (null, null);
        access.Set(workspace, null, MemberRole.Manager);
        var hash = Hash(token);
        var session = await db.ChatSessions.FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        // A session lasts 24 hours from the visitor's last activity.
        if (session is null || session.LastSeenAt < DateTime.UtcNow.AddHours(-24)) return (workspace, null);
        return (workspace, session);
    }

    private static IResult Expired() =>
        Results.Problem("This chat has ended. Refresh the page to start a new one.", statusCode: StatusCodes.Status401Unauthorized);

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
