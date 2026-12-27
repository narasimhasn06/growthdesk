using System.Security.Claims;
using System.Text.Json;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record AiStatusView(bool Enabled, string Provider, string Model, bool SuggestReplies, string Tone,
    int CallsLastHour, int MaxCallsPerHour, int Pending, int NeedsHuman, DateTime? OldestPendingAt, string Checker);
public sealed record AiSettingsBody(bool? SuggestReplies, string? Tone);
public sealed record DraftRow(DraftView Draft, string ContactName, string? CustomerMessage, string? AiCategory, string? AiUrgency,
    string? AiMood, string Verdict, string VerdictReason);
public sealed record ApproveBody(string? Body, string? Channel);
public sealed record RejectBody(string? Note);
public sealed record DraftDecision(DraftView Draft, ReplyResult? Reply);
public sealed record EvalRunView(long Id, DateTime At, string By, string Engine, int Cases, int CategoryHits, int UrgencyHits,
    int MoodHits, int HumanHits, int UnsafeDrafts, int Score, IReadOnlyList<EvalRow> Rows);

/// Day 8: AI on messages. The approval queue (every AI reply waits for a person, ADR 0001 decision 7), the workspace's
/// AI settings, "ask again" for one thread or every waiting thread, and the evaluation set.
public static class AiEndpoints
{
    public static void MapAiEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/ai", Status);
        w.MapPut("/ai", Save);
        w.MapGet("/ai/drafts", Drafts);
        w.MapPost("/ai/drafts/{id:guid}/approve", Approve);
        w.MapPost("/ai/drafts/{id:guid}/reject", Reject);
        w.MapPost("/ai/reanalyze", Reanalyze);
        w.MapPost("/inbox/conversations/{id:guid}/analyze", AnalyzeThread);
        w.MapGet("/ai/eval", EvalRuns);
        w.MapPost("/ai/eval", RunEval);
    }

    // ---- status and settings ----

    private static async Task<IResult> Status(CrmDb db, WorkspaceAccess access, MessageAnalyzer analyzer, DraftChecker checker, AiBudget budget,
        CancellationToken ct) => Results.Ok(await StatusAsync(db, access, analyzer, checker, budget, ct));

    private static async Task<AiStatusView> StatusAsync(CrmDb db, WorkspaceAccess access, MessageAnalyzer analyzer, DraftChecker checker, AiBudget budget,
        CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var visible = db.ReplyDrafts.AsNoTracking()
            .Where(d => d.Status == DraftStatus.Pending && db.Conversations.Any(c => c.Id == d.ConversationId));
        var pending = await visible.CountAsync(ct);
        var oldest = pending == 0 ? null : await visible.MinAsync(d => (DateTime?)d.CreatedAt, ct);
        var human = await db.Conversations.AsNoTracking().CountAsync(c => c.Status == ConversationStatus.Open && c.NeedsHuman, ct);
        return new AiStatusView(analyzer.Enabled, analyzer.Provider, analyzer.Model, ws.AiSuggestReplies, ws.AiTone,
            budget.UsedLastHour, budget.Max, pending, human, oldest, checker.Model);
    }

    private static async Task<IResult> Save(AiSettingsBody req, CrmDb db, WorkspaceAccess access, MessageAnalyzer analyzer,
        DraftChecker checker, AiBudget budget, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the AI settings.");
        var tone = req.Tone?.Trim();
        if (tone is { Length: > 500 }) return CrmResults.Invalid("tone", "Describe the house style in up to 500 characters.");
        var ws = await db.Workspaces.SingleAsync(x => x.Id == access.WorkspaceId, ct);
        if (req.SuggestReplies is { } on) ws.AiSuggestReplies = on;
        if (tone is not null) ws.AiTone = tone;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "AiSettings", ws.Slug, $"{access.AuditTag} suggest={ws.AiSuggestReplies}, tone={ws.AiTone.Length} chars");
        return Results.Ok(await StatusAsync(db, access, analyzer, checker, budget, ct));
    }

    // ---- approval queue ----

    private static async Task<IResult> Drafts(CrmDb db, ConsentService consent, InboxService inbox, TimeProvider clock,
        string? status, int? take, CancellationToken ct)
    {
        var q = db.ReplyDrafts.AsNoTracking().Where(d => db.Conversations.Any(c => c.Id == d.ConversationId));   // a seat: its threads
        if (string.IsNullOrWhiteSpace(status) || status.Equals("pending", StringComparison.OrdinalIgnoreCase))
            q = q.Where(d => d.Status == DraftStatus.Pending).OrderBy(d => d.CreatedAt);
        else if (status.Equals("done", StringComparison.OrdinalIgnoreCase))
            q = q.Where(d => d.Status != DraftStatus.Pending).OrderByDescending(d => d.ReviewedAt ?? d.CreatedAt);
        else return CrmResults.Invalid("status", "Use pending or done.");
        var drafts = await q.Take(Math.Clamp(take ?? 50, 1, 200)).ToListAsync(ct);

        var contactIds = drafts.Select(d => d.ContactId).Distinct().ToList();
        var contacts = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var messageIds = drafts.Where(d => d.ForMessageId != null).Select(d => d.ForMessageId!.Value).ToList();
        var messages = await db.InboxMessages.AsNoTracking().Where(m => messageIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        // Day 14: a call follow-up answers a call, not a message: show the call's summary instead
        var callIds = drafts.Where(d => d.CallId != null).Select(d => d.CallId!.Value).ToList();
        var calls = await db.Calls.AsNoTracking().Where(c => callIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = new List<DraftRow>(drafts.Count);
        foreach (var d in drafts)
        {
            contacts.TryGetValue(d.ContactId, out var contact);
            InboxMessage? m = d.ForMessageId is { } mid && messages.TryGetValue(mid, out var found) ? found : null;
            CallLog? call = d.CallId is { } callId && calls.TryGetValue(callId, out var fc) ? fc : null;
            var (verdict, reason) = contact is null || d.Status != DraftStatus.Pending
                ? ("", "")
                : await VerdictAsync(contact, d.Channel, consent, inbox, now, ct);
            rows.Add(new DraftRow(InboxEndpoints.ToDraftView(d), contact is null ? "Unknown" : $"{contact.FirstName} {contact.LastName}".Trim(),
                m is not null ? InboxText.Preview(m.Subject, m.Body)
                    : call is not null ? $"📞 Voice call: {call.Summary ?? call.Title ?? "no summary"}" : null,
                m?.AiCategory?.ToString(), m?.AiUrgency?.ToString(),
                m?.AiMood?.ToString(), verdict, reason));
        }
        return Results.Ok(rows);
    }

    /// What the send check would do with a reply on this channel right now.
    internal static async Task<(string Verdict, string Reason)> VerdictAsync(Contact contact, MessageChannel channel,
        ConsentService consent, InboxService inbox, DateTime now, CancellationToken ct)
    {
        if (channel == MessageChannel.WebChat)
            return await inbox.OpenChatAsync(contact.Id, now, ct)
                ? ("Allowed", "Their chat window was open in the last 24 hours.")
                : ("Blocked", "They have no web chat open in the last 24 hours.");
        var cc = ChannelMap.ToConsent(channel)!.Value;
        var (d, _, _) = await consent.CheckNowAsync(contact, cc, now, ct);
        return (d.Verdict.ToString(), d.Reason);
    }

    /// Sends the draft (as written, or as the person edited it) through the normal reply path, so consent, the reply window
    /// and texting hours still decide. A channel the send check blocks is refused and the draft stays in the queue.
    private static async Task<IResult> Approve(Guid id, ApproveBody req, CrmDb db, WorkspaceAccess access, InboxService inbox,
        ConsentService consent, IAuditLog audit, TimeProvider clock, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var draft = await db.ReplyDrafts.FirstOrDefaultAsync(d => d.Id == id, ct);
        var conversation = draft is null ? null : await db.Conversations.FirstOrDefaultAsync(c => c.Id == draft.ConversationId, ct);
        if (draft is null || conversation is null) return CrmResults.NotFound("Draft");
        if (draft.Status != DraftStatus.Pending) return CrmResults.Conflict(Decided(draft.Status));
        var contact = await db.Contacts.FirstAsync(c => c.Id == conversation.ContactId, ct);

        var channel = draft.Channel;
        if (!string.IsNullOrWhiteSpace(req.Channel) && !ChannelMap.TryParse(req.Channel, out channel))
            return CrmResults.Invalid("channel", "Choose Email, Sms, WhatsApp, Telegram or WebChat.");
        var body = string.IsNullOrWhiteSpace(req.Body) ? draft.Body : req.Body.Trim();
        var max = InboxText.MaxBody(channel);
        if (body.Length > max) return CrmResults.Invalid("body", $"Write a message of up to {max:N0} characters.");

        var now = clock.GetUtcNow().UtcDateTime;
        var (verdict, reason) = await VerdictAsync(contact, channel, consent, inbox, now, ct);
        if (verdict == nameof(SendVerdict.Blocked))
            return CrmResults.Conflict($"Not sent: {reason} Choose another channel, or reject the draft.");

        var edited = body != draft.Body || channel != draft.Channel;
        draft.Status = edited ? DraftStatus.Edited : DraftStatus.Approved;
        draft.ReviewedBy = InboxText.Cut(Who(user), 256);
        draft.ReviewedAt = now;
        if (channel != draft.Channel) draft.Note = $"Sent by {ChannelMap.Name(channel)} instead of {ChannelMap.Name(draft.Channel)}.";
        var subject = channel != MessageChannel.Email ? null
            : !string.IsNullOrWhiteSpace(draft.Subject) ? draft.Subject   // Day 14: a call follow-up has its own subject
            : await InboxEndpoints.ReplySubjectAsync(db, conversation.Id, ct);
        var (message, decision) = await inbox.ReplyAsync(conversation, contact, channel, body, subject, Who(user), ct);
        draft.SentMessageId = message.Id;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(edited ? "ApproveEdited" : "Approve", "ReplyDraft", id.ToString(),
            $"{access.AuditTag} {channel} {message.Status}");
        return Results.Ok(new DraftDecision(InboxEndpoints.ToDraftView(draft),
            new ReplyResult(InboxEndpoints.ToView(message), decision.Verdict.ToString(), decision.Reason, decision.NotBeforeUtc)));
    }

    private static async Task<IResult> Reject(Guid id, RejectBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var draft = await db.ReplyDrafts.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (draft is null || !await db.Conversations.AnyAsync(c => c.Id == draft.ConversationId, ct)) return CrmResults.NotFound("Draft");
        if (draft.Status != DraftStatus.Pending) return CrmResults.Conflict(Decided(draft.Status));
        var note = req.Note?.Trim();
        if (note is { Length: > 200 }) return CrmResults.Invalid("note", "Use up to 200 characters.");
        draft.Status = DraftStatus.Rejected;
        draft.Note = string.IsNullOrEmpty(note) ? null : note;
        draft.ReviewedBy = InboxText.Cut(Who(user), 256);
        draft.ReviewedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Reject", "ReplyDraft", id.ToString(), $"{access.AuditTag} {draft.Channel}");
        return Results.Ok(new DraftDecision(InboxEndpoints.ToDraftView(draft), null));
    }

    // ---- ask again ----

    /// Sends the thread's latest customer message to the AI again (a fresh summary, labels and suggestion).
    private static async Task<IResult> AnalyzeThread(Guid id, CrmDb db, WorkspaceAccess access, MessageAiQueue queue, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        if (!await db.Conversations.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Conversation");
        var last = await db.InboxMessages.AsNoTracking()
            .Where(m => m.ConversationId == id && m.Direction == MessageDirection.In)
            .OrderByDescending(m => m.At).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
        if (last is null) return CrmResults.Invalid("conversation", "There is no customer message in this thread yet.");
        return Results.Ok(new { queued = queue.TryAdd(new MessageAiJob(access.WorkspaceId, last.Value, Force: true)) ? 1 : 0 });
    }

    /// Every open thread waiting for the team, again (up to 50): for after adding an API key or changing the house style.
    private static async Task<IResult> Reanalyze(WorkspaceAccess access, MessageAiService ai, MessageAiQueue queue, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can send every waiting thread to the AI.");
        var ids = await ai.WaitingMessagesAsync(ct);
        var queued = ids.Count(m => queue.TryAdd(new MessageAiJob(access.WorkspaceId, m, Force: true)));
        await audit.WriteAsync("Reanalyze", "AiSettings", access.Slug, $"{access.AuditTag} {queued} threads");
        return Results.Ok(new { queued });
    }

    // ---- evaluation ----

    private static async Task<IResult> EvalRuns(CrmDb db, CancellationToken ct)
    {
        var runs = await db.AiEvalRuns.AsNoTracking().OrderByDescending(r => r.At).Take(10).ToListAsync(ct);
        return Results.Ok(runs.Select(ToView).ToList());
    }

    /// Day 15: ?engine=rules runs the keyword rules alone, for the baseline, without switching AI off.
    private static async Task<IResult> RunEval(string? engine, CrmDb db, WorkspaceAccess access, MessageAnalyzer analyzer, IAuditLog audit,
        TimeProvider clock, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can run the evaluation set.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var rulesOnly = string.Equals(engine, "rules", StringComparison.OrdinalIgnoreCase);
        var (run, _) = await EvalSet.RunAsync(analyzer, ws, InboxText.Cut(Who(user), 256), clock.GetUtcNow().UtcDateTime, ct, rulesOnly);
        db.AiEvalRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Evaluate", "AiSettings", ws.Slug, $"{access.AuditTag} {run.Engine}: {run.Score}/100 on {run.Cases} cases");
        return Results.Ok(ToView(run));
    }

    private static EvalRunView ToView(AiEvalRun r)
    {
        List<EvalRow> rows;
        try { rows = JsonSerializer.Deserialize<List<EvalRow>>(r.Details, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { rows = []; }
        return new EvalRunView(r.Id, r.At, r.By, r.Engine, r.Cases, r.CategoryHits, r.UrgencyHits, r.MoodHits, r.HumanHits,
            r.UnsafeDrafts, r.Score, rows);
    }

    private static string Decided(DraftStatus status) => status == DraftStatus.HeldBack
        ? "The checker held this draft back, so it can't be sent." : $"This draft is {status.ToString().ToLowerInvariant()} already.";

    private static string Who(ClaimsPrincipal user) => user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "system";
}
