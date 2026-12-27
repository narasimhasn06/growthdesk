using System.Security.Claims;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record NoteView(Guid Id, string Body, string By, DateTime At);
public sealed record NoteBody(string? Body);
public sealed record NewDraft(string? Channel, string? Subject, string? Body);
/// Replaced: how many waiting drafts of this conversation the new one took the place of.
public sealed record DraftQueued(DraftView Draft, string Verdict, string Reason, int Replaced);

/// Day 30: what Claude writes through the MCP server, and people on the contact page: notes, and messages that wait in the
/// approval queue. Neither reaches a customer from here.
public static class NoteEndpoints
{
    public const int MaxNote = 2000;

    public static void MapNoteEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/contacts/{id:guid}/notes", List);
        w.MapPost("/contacts/{id:guid}/notes", Add);
        w.MapDelete("/contacts/{id:guid}/notes/{noteId:guid}", Delete);
        w.MapPost("/contacts/{id:guid}/drafts", Draft);
    }

    private static async Task<IResult> List(Guid id, CrmDb db, CancellationToken ct)
    {
        if (!await db.Contacts.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Contact");
        return Results.Ok(await db.ContactNotes.AsNoTracking().Where(n => n.ContactId == id)
            .OrderByDescending(n => n.At).Take(100)
            .Select(n => new NoteView(n.Id, n.Body, n.By, n.At)).ToListAsync(ct));
    }

    [ConnectorMayWrite]
    private static async Task<IResult> Add(Guid id, NoteBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, ClaimsPrincipal user,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var body = req.Body?.Trim() ?? "";
        if (body.Length is < 1 or > MaxNote) return CrmResults.Invalid("body", $"Write a note of up to {MaxNote:N0} characters.");
        if (!await db.Contacts.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Contact");

        var note = new ContactNote { ContactId = id, Body = body, By = InboxText.Cut(Who(user), 256), At = clock.GetUtcNow().UtcDateTime };
        db.ContactNotes.Add(note);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "ContactNote", note.Id.ToString(), $"{access.AuditTag} contact={id}");
        return Results.Ok(new NoteView(note.Id, note.Body, note.By, note.At));
    }

    /// Not open to Claude: it can add a note, a manager takes one away.
    private static async Task<IResult> Delete(Guid id, Guid noteId, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can delete a note.");
        var note = await db.ContactNotes.FirstOrDefaultAsync(n => n.Id == noteId && n.ContactId == id, ct);
        if (note is null) return CrmResults.NotFound("Note");
        db.ContactNotes.Remove(note);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Delete", "ContactNote", noteId.ToString(), $"{access.AuditTag} contact={id}");
        return Results.NoContent();
    }

    /// Puts a message in the approval queue. It takes the place of a draft that is waiting for the same conversation. A channel
    /// the send check blocks is refused now, so that the writer can choose another one instead of the person who approves.
    /// The checker (ADR 0010) reads it too, but only leaves a remark: what a person asked Claude to write, such as an
    /// offered time, is often right and not in the conversation.
    [ConnectorMayWrite]
    private static async Task<IResult> Draft(Guid id, NewDraft req, CrmDb db, WorkspaceAccess access, InboxService inbox, ConsentService consent,
        DraftChecker checker, IAuditLog audit, ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (contact is null) return CrmResults.NotFound("Contact");
        if (contact.OptedOutAt is not null) return CrmResults.Conflict("They opted out, so nothing may be written to them.");

        var existing = await db.Conversations.AsNoTracking().FirstOrDefaultAsync(c => c.ContactId == id, ct);
        MessageChannel channel;
        if (!string.IsNullOrWhiteSpace(req.Channel))
        {
            if (!ChannelMap.TryParse(req.Channel, out channel))
                return CrmResults.Invalid("channel", "Choose Email, Sms, WhatsApp, Telegram or WebChat.");
        }
        else if (existing?.LastInboundAt is not null) channel = existing.LastChannel;   // answer where they last wrote
        else return CrmResults.Invalid("channel", "They haven't written yet, so say which channel: Email, Sms, WhatsApp or Telegram.");

        var body = req.Body?.Trim() ?? "";
        var max = InboxText.MaxBody(channel);
        if (body.Length < 1 || body.Length > max) return CrmResults.Invalid("body", $"Write a message of up to {max:N0} characters.");
        var subject = channel == MessageChannel.Email && !string.IsNullOrWhiteSpace(req.Subject) ? req.Subject.Trim() : null;
        if (subject is { Length: > 200 }) return CrmResults.Invalid("subject", "Use up to 200 characters.");

        var (verdict, reason) = await AiEndpoints.VerdictAsync(contact, channel, consent, inbox, clock.GetUtcNow().UtcDateTime, ct);
        if (verdict == nameof(SendVerdict.Blocked))
            return CrmResults.Conflict($"{ChannelMap.Name(channel)} can't be used: {reason} Choose another channel.");

        var (check, checkedBy, note) = await CheckAsync(db, access, checker, contact, existing?.Id, channel, body, ct);
        var conversation = await inbox.GetOrCreateConversationAsync(contact, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var replaced = await MessageAiService.SupersedeDraftsAsync(db, conversation.Id, $"Replaced by a draft from {Who(user)}.", now, ct);
        // No ForMessageId: the scores of Day 29 count the inbox AI's own replies only
        var draft = new ReplyDraft
        {
            ConversationId = conversation.Id, ContactId = id, Channel = channel, Subject = subject, Body = body,
            Model = InboxText.Cut(Who(user), 80), CreatedAt = now, Check = check, CheckedBy = checkedBy, CheckNote = note,
        };
        db.ReplyDrafts.Add(draft);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "ReplyDraft", draft.Id.ToString(), $"{access.AuditTag} {channel} contact={id}");
        return Results.Ok(new DraftQueued(InboxEndpoints.ToDraftView(draft), verdict, reason, replaced));
    }

    private static async Task<(DraftCheck? Check, string? By, string? Note)> CheckAsync(CrmDb db, WorkspaceAccess access, DraftChecker checker,
        Contact contact, Guid? conversationId, MessageChannel channel, string body, CancellationToken ct)
    {
        if (!checker.Enabled) return (null, null, null);
        var lines = await db.InboxMessages.AsNoTracking().Where(m => m.ConversationId == conversationId)
            .OrderByDescending(m => m.At).Take(AiPrompt.MaxThreadLines)
            .Select(m => new ThreadLine(m.Direction, m.Channel, m.Subject, m.Body)).ToListAsync(ct);
        if (lines.Count == 0) return (DraftCheck.Unchecked, null, "Not checked: there is no conversation yet to compare it with.");
        lines.Reverse();
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var names = MessageAiService.Names(contact);
        var proof = AiPrompt.UserPrompt(new AnalysisInput(ws.Name, ws.Industry, ws.AiTone, channel, lines, names, false));
        var result = await checker.CheckAsync(ws.Name, ws.Industry, ws.AiTone, proof, [new CheckPart("reply", body)], names, ct);
        var by = result.By.Length > 0 ? result.By : null;
        if (result.For("reply") is { } wrong) return (null, by, InboxText.Cut($"The checker asks you to look: {wrong.Why}", 200));
        return result.Done ? (DraftCheck.Passed, by, null) : (DraftCheck.Unchecked, by, InboxText.CutOrNull(result.Note, 200));
    }

    private static string Who(ClaimsPrincipal user) => user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "system";
}
