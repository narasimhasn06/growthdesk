using System.Threading.Channels;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Calls;

public sealed record CallAiJob(Guid WorkspaceId, Guid CallId);

/// Between the post-call webhook and CallAiWorker: the webhook answers ElevenLabs at once, the analysis runs after.
public sealed class CallAiQueue
{
    private readonly Channel<CallAiJob> channel = Channel.CreateBounded<CallAiJob>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryAdd(CallAiJob job) => channel.Writer.TryWrite(job);
    public IAsyncEnumerable<CallAiJob> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

public sealed class CallAiWorker(IServiceScopeFactory scopes, CallAiQueue queue, ILogger<CallAiWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in queue.ReadAllAsync(ct))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
                    var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == job.WorkspaceId, ct);
                    if (ws is null) continue;
                    scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
                    await scope.ServiceProvider.GetRequiredService<VoiceCallService>().AnalyseAsync(ws, job.CallId, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Call analysis for {Call} failed: {Reason}", job.CallId, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}

public sealed record PostCallResult(string Outcome, string Reason, Guid? CallId = null, Guid? ContactId = null);

/// Day 14: every voice-agent call, from ElevenLabs' post-call webhook. FileAsync puts the call in the call log (the one a
/// booking already filed, or a new one), with the caller matched by number (or made a contact) and the transcript;
/// AnalyseAsync then writes the summary and action items (CallAnalyzer) and, when the caller is waiting for the team,
/// a follow-up draft in the AI approval queue: by email when they have an email the send check allows, else by SMS.
public sealed class VoiceCallService(CrmDb db, CallAnalyzer analyzer, DraftChecker checker, InboxService inbox, ConsentService consent,
    CallAiQueue queue, TimeProvider clock, ILogger<VoiceCallService> log)
{
    public async Task<PostCallResult> FileAsync(Workspace ws, PostCall pc, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var call = await db.Calls.FirstOrDefaultAsync(c => c.ExternalId == pc.ConversationId, ct);
        if (call?.Transcript is not null) return new("Duplicate", "This call was filed before (a webhook retry).", call.Id, call.ContactId);

        var phone = PhoneNumbers.Normalize(pc.Phone, ws.DefaultCountry);
        Contact? contact = call?.ContactId is { } known ? await db.Contacts.FirstOrDefaultAsync(c => c.Id == known, ct) : null;
        if (contact is null && phone is not null)
            contact = await db.Contacts.Where(c => c.Phone == phone).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        var callerName = pc.Datum("caller_name") ?? pc.FirstNameFromTools;
        if (contact is null && phone is not null)
        {
            var (first, last) = InboxText.SplitName(callerName);
            contact = new Contact
            {
                FirstName = first, LastName = last, Phone = phone, Source = BookingRules.VoiceBy, Tags = ["voice-agent"],
                CreatedAt = now, UpdatedAt = now,
            };
            db.Contacts.Add(contact);
        }

        if (call is null)
        {
            call = new CallLog { ExternalId = InboxText.Cut(pc.ConversationId, 64), Outcome = CallOutcome.Answered, Agent = BookingRules.VoiceBy };
            db.Calls.Add(call);
        }
        call.ContactId = contact?.Id;
        call.From = phone ?? call.From;
        call.At = pc.StartUtc is { } s && s <= now.AddMinutes(5) && s > now.AddDays(-2) ? s : call.At == default ? now : call.At;
        call.DurationSeconds = pc.DurationSeconds is >= 0 and < 86400 ? pc.DurationSeconds : call.DurationSeconds;
        call.Title = pc.Title is null ? null : InboxText.Cut(pc.Title, 120);
        call.Summary = pc.Summary is null ? null : CallAnalyzer.Cut(pc.Summary, 1000);
        call.Result = pc.Result is null ? null : InboxText.Cut(pc.Result, 10);
        call.CallerName = callerName is null ? null : InboxText.Cut(callerName, 120);
        call.Intent = pc.Datum("caller_intent") is { } intent ? InboxText.Cut(intent, 160) : null;
        call.Timeframe = pc.Datum("timeline") is { } tl ? InboxText.Cut(tl, 120) : null;
        call.Transcript = pc.TranscriptText();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return new("Duplicate", "This call was filed at the same moment by another request.");
        }
        queue.TryAdd(new CallAiJob(ws.Id, call.Id));
        log.LogInformation("Voice call {Conversation} filed in {Workspace} as {Call} (contact {Contact})", pc.ConversationId, ws.Slug,
            call.Id, contact?.Id.ToString() ?? "none");
        return new("Filed", contact is null ? "Filed without a contact: the caller gave no number." : "Filed.", call.Id, contact?.Id);
    }

    public async Task AnalyseAsync(Workspace ws, Guid callId, CancellationToken ct)
    {
        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == callId, ct);
        if (call is null || call.AnalysedAt is not null) return;
        var contact = call.ContactId is { } cid ? await db.Contacts.FirstOrDefaultAsync(c => c.Id == cid, ct) : null;
        var booking = call.ExternalId is null ? null
            : await db.Bookings.AsNoTracking().Where(b => b.ExternalId == call.ExternalId).OrderByDescending(b => b.CreatedAt).FirstOrDefaultAsync(ct);
        var booked = booking is { Status: BookingStatus.Booked };
        var cancelled = !booked && (call.Transcript ?? "").Length > 0
            && await db.Bookings.AsNoTracking().AnyAsync(b => b.ContactId == call.ContactId && b.CancelledBy == BookingRules.VoiceBy
                && b.CancelledAt >= call.At.AddMinutes(-5), ct);

        var names = new[] { contact?.FirstName, contact?.LastName, call.CallerName }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();
        var facts = new CallFacts(ws.Name, ws.Industry, ws.AiTone, contact?.FirstName ?? call.CallerName, booked,
            booking is null ? null : BookingRules.Speak(ws, booking.StartsAt), cancelled, call.Summary, call.Intent, call.Timeframe,
            call.Transcript ?? "", names);
        var a = await analyzer.AnalyseAsync(facts, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        call.Summary = a.Summary;
        call.Actions = a.Actions.ToList();
        call.FollowUp = a.FollowUp && contact is not null;
        call.Interest = a.Interest;
        call.Timeframe = a.Timeframe ?? call.Timeframe;
        call.AnalysedBy = a.By;
        call.AnalysedAt = now;
        call.AnalysisNote = a.Note;                                   // Day 15
        call.AiInputTokens = a.InputTokens > 0 ? a.InputTokens : null;
        call.AiOutputTokens = a.OutputTokens > 0 ? a.OutputTokens : null;
        call.AiCostUsd = a.CostUsd;

        if (call.FollowUp && contact is { OptedOutAt: null } && ws.AiSuggestReplies)
        {
            var (channel, body, subject) = await PickChannelAsync(contact, a, now, ct);
            if (channel is { } ch)
            {
                var conversation = await inbox.GetOrCreateConversationAsync(contact, ct);
                var draft = new ReplyDraft
                {
                    ConversationId = conversation.Id, ContactId = contact.Id, CallId = call.Id, Channel = ch, Body = body, Subject = subject,
                    Model = a.By == "ai" ? InboxText.Cut(analyzer.Model, 80) : RulesModel, CreatedAt = now,
                };
                if (a.By == "ai" && checker.Enabled) draft = await CheckedAsync(ws, call, draft, facts, now, ct);
                db.ReplyDrafts.Add(draft);
                call.DraftId = draft.Id;
            }
        }
        await db.SaveChangesAsync(ct);
        log.LogInformation("Call {Call} analysed by {By}: follow-up {FollowUp}, draft {Draft}, AI tokens {In}/{Out}, about ${Cost}{Note}", call.Id, a.By,
            call.FollowUp, call.DraftId?.ToString() ?? "none", a.InputTokens, a.OutputTokens, a.CostUsd ?? 0m, a.Note is null ? "" : $" ({a.Note})");
    }

    /// Day 27: the second model compares the follow-up and the summary with the transcript. A follow-up with a mistake is kept
    /// as HeldBack, and the rules' plain wording waits for approval in its place; a wrong summary becomes the rules' one.
    private async Task<ReplyDraft> CheckedAsync(Workspace ws, CallLog call, ReplyDraft draft, CallFacts facts, DateTime now, CancellationToken ct)
    {
        var known = facts.Booked ? $"GrowthDesk's diary: a valuation is booked for {facts.BookedWhen}."
            : facts.Cancelled ? "GrowthDesk's diary: the caller's booking was cancelled during this call." : "GrowthDesk's diary: nothing was booked.";
        var transcript = facts.Transcript.Length > 6000 ? facts.Transcript[..6000] + "… (cut short)" : facts.Transcript;
        var check = await checker.CheckAsync(ws.Name, ws.Industry, ws.AiTone, $"{known}\nThe call:\n{transcript}",
            [new("reply", $"{draft.Subject}\n{draft.Body}".Trim()), new("summary", call.Summary ?? "")], facts.Names, ct);
        draft.CheckedBy = check.By.Length > 0 ? check.By : null;
        var rules = CallAnalyzer.Rules(facts);
        if (check.For("summary") is not null) call.Summary = rules.Summary;
        // Callers say "half past ten" and the message says 10:30, so without the checker a new figure is no proof of a mistake here
        if (!check.Done || check.For("reply") is not { } wrong)
        {
            draft.Check = check.Done ? DraftCheck.Passed : DraftCheck.Unchecked;
            draft.CheckNote = check.Note is null ? null : InboxText.Cut(check.Note, 200);
            return draft;
        }
        draft.Status = DraftStatus.HeldBack;
        draft.ReviewedBy = DraftChecker.Reviewer;
        draft.ReviewedAt = now;
        draft.Note = InboxText.Cut(wrong.Why, 200);
        db.ReplyDrafts.Add(draft);
        return new ReplyDraft
        {
            ConversationId = draft.ConversationId, ContactId = draft.ContactId, CallId = call.Id, Channel = draft.Channel,
            Body = draft.Channel == MessageChannel.Email ? rules.EmailBody : rules.SmsBody,
            Subject = draft.Channel == MessageChannel.Email ? rules.Subject : null,
            Model = RulesModel, CreatedAt = now, CheckNote = InboxText.Cut($"The AI's version was held back: {wrong.Why}", 200),
        };
    }

    private const string RulesModel = "Rules (call follow-up)";

    /// Email when they have an address the send check doesn't block (consent on record); otherwise SMS, which the call's
    /// 24-hour reply window allows. Null when neither can reach them.
    private async Task<(MessageChannel? Channel, string Body, string? Subject)> PickChannelAsync(Contact contact, CallAnalysis a,
        DateTime now, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(contact.Email))
        {
            var (email, _, _) = await consent.CheckAsync(contact, ConsentChannel.Email, now, ct,
                await consent.LastInboundAsync(contact.Id, ConsentChannel.Email, ct));
            if (email.Verdict != SendVerdict.Blocked) return (MessageChannel.Email, a.EmailBody, a.Subject);
        }
        if (!string.IsNullOrWhiteSpace(contact.Phone)) return (MessageChannel.Sms, a.SmsBody, null);
        return (null, "", null);
    }
}
