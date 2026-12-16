using System.Threading.Channels;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Texter;

/// A lead's reply for the AI texter, off the request path (the model call can take a few seconds).
public sealed record TexterJob(Guid WorkspaceId, Guid MessageId, Guid LeadId);

/// In-memory queue between the inbox and TexterWorker. Bounded like MessageAiQueue: when full, a reply is not read by
/// the texter (it stays unread in the inbox for the team).
public sealed class TexterQueue
{
    private readonly Channel<TexterJob> channel = Channel.CreateBounded<TexterJob>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryAdd(TexterJob job) => channel.Writer.TryWrite(job);
    public IAsyncEnumerable<TexterJob> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

/// One reply at a time, in the reply's own workspace, so two quick replies from one lead are read in order.
public sealed class TexterWorker(IServiceScopeFactory scopes, TexterQueue queue, ILogger<TexterWorker> log) : BackgroundService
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
                    await scope.ServiceProvider.GetRequiredService<TexterService>().HandleAsync(job.MessageId, job.LeadId, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("AI texter could not handle message {Message}: {Reason}", job.MessageId, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}

/// Day 11: the AI texter's turn for one reply. Reads it (TexterReader), decides (TexterRules.Next), saves the answers
/// on the lead, queues the next text through the usual send check, and tells the team when the lead is qualified or
/// handed to a person. The caller sets the workspace first.
public sealed class TexterService(CrmDb db, WorkspaceAccess access, InboxService inbox, TexterReader reader, ITeamAlerts alerts,
    MessageAiQueue aiQueue, OutboxSignal outbox, TimeProvider clock, IConfiguration config, ILogger<TexterService> log)
{
    private const string IntakePrefix = "Intake (";
    private const string CsvImport = "Intake (csv)";

    /// The lead the texter should be qualifying for this contact: their newest open lead from the last 30 days that
    /// came in through a form, quiz, ad or the API (not typed in by the team or imported from a CSV) and that the
    /// texter hasn't finished with. Null when there is none.
    public static async Task<Guid?> FindLeadAsync(CrmDb db, Guid contactId, DateTime now, CancellationToken ct)
    {
        var since = now - TexterRules.LeadWindow;
        return await db.Leads.AsNoTracking()
            .Where(l => l.ContactId == contactId && l.Stage!.Kind == StageKind.Open && l.CreatedAt >= since
                && (l.Qualify == null || l.Qualify == QualifyStatus.Asking)
                && (l.Qualify == QualifyStatus.Asking || db.StageChanges.Any(c => c.LeadId == l.Id && c.FromStageId == null
                    && c.By.StartsWith(IntakePrefix) && c.By != CsvImport)))
            .OrderByDescending(l => l.CreatedAt).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
    }

    public async Task<TexterTurn?> HandleAsync(Guid messageId, Guid leadId, CancellationToken ct)
    {
        var message = await db.InboxMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, ct);
        var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == leadId, ct);
        if (message is null || lead is null) return null;
        var conversation = await db.Conversations.FirstAsync(c => c.Id == message.ConversationId, ct);
        var contact = await db.Contacts.FirstAsync(c => c.Id == message.ContactId, ct);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

        // Things may have changed since the message was queued: a person replied, they opted out, the lead moved on.
        var stage = await db.Stages.AsNoTracking().FirstAsync(s => s.Id == lead.StageId, ct);
        var newer = await db.InboxMessages.AsNoTracking().AnyAsync(m => m.ConversationId == conversation.Id
            && m.Direction == MessageDirection.Out && m.At > message.At && m.By != TexterRules.By, ct);
        if (!TexterRules.Runs(ws, message.Channel) || contact.OptedOutAt is not null || conversation.BotStage == BotStage.Staff
            || stage.Kind != StageKind.Open || lead.Qualify is QualifyStatus.Qualified or QualifyStatus.HandedOver || newer)
        {
            aiQueue.TryAdd(new MessageAiJob(ws.Id, message.Id));   // the team reads it as usual
            return null;
        }

        var asking = TexterRules.Parse(lead.QualifyAsking);
        var names = MessageAiService.Names(contact);
        var reading = await reader.ReadAsync(new TexterInput(ws.Name, ws.Industry,
            asking is { } f ? TexterRules.Question(ws, f) : null, asking, message.Body, names), ct);
        var state = new TexterState(lead.Qualify, asking, lead.Timeframe, lead.Budget, lead.Area, lead.QualifyMisses);
        // First turn: what the form, quiz or ad already answered isn't asked again
        var form = lead.Qualify is null ? TexterExtract.FromForm(lead.Title, lead.Notes) : null;
        var turn = TexterRules.Next(ws, state, reading, names[0], form);
        var now = clock.GetUtcNow().UtcDateTime;

        lead.Qualify = turn.Status;
        lead.QualifyAsking = turn.Asking is { } a ? TexterRules.Key(a) : null;
        lead.Timeframe = turn.Timeframe;
        lead.Budget = turn.Budget;
        lead.Area = turn.Area;
        lead.QualifyMisses = turn.Misses;
        lead.QualifyAt = now;
        lead.QualifyReason = turn.Reason;
        lead.UpdatedAt = now;
        if (turn.Done || turn.Handoff)
        {
            var note = TexterRules.Note(turn.Timeframe, turn.Budget, turn.Area, turn.Reason);
            lead.Notes = Cut(string.Join("\n\n", new[] { lead.Notes, $"{now:yyyy-MM-dd HH:mm} UTC, {note}" }
                .Where(n => !string.IsNullOrEmpty(n))), 2000);
        }
        if (turn.Handoff)
        {
            conversation.NeedsHuman = true;
            conversation.HumanReason = Cut($"AI texter: {turn.Reason}", 200);
            conversation.BotStage = BotStage.Staff;   // quiet until a person hands it back (the Day 10 button)
            conversation.BotAt = now;
        }
        var allowed = await inbox.QueueAutoReplyAsync(conversation, contact, message, turn.Reply, TexterRules.By, !turn.Handoff, ct);
        await db.SaveChangesAsync(ct);
        if (allowed) outbox.Wake();
        // A handoff is for the team to read: the AI labels and summarises it as usual (its draft goes to the approval queue).
        if (turn.Handoff) aiQueue.TryAdd(new MessageAiJob(ws.Id, message.Id));

        log.LogInformation("AI texter ({By}) for lead {Lead} in {Workspace}: {Status}{Asking}{Reason}", reading.By, lead.Id, ws.Slug,
            turn.Status, turn.Asking is null ? "" : $", asking {turn.Asking}", turn.Reason is null ? "" : $" ({turn.Reason})");

        if (turn.Done || turn.Handoff)
        {
            var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
            var who = names[0].Length > 0 ? names[0] : "A new lead";
            var head = turn.Done ? $"✅ {ws.Name}: {who} is qualified ({lead.Title})." : $"🙋 {ws.Name}: {who} needs a person ({lead.Title}). {turn.Reason}";
            var text = $"{head}\nWhen: {turn.Timeframe ?? "?"} · Budget: {turn.Budget ?? "?"} · Area: {turn.Area ?? "?"}\n{appBase}/leads/{lead.Id}";
            var result = await alerts.SendAsync(text, ct);
            log.LogInformation("AI texter alert for lead {Lead}: {Result}", lead.Id, result.Summary);
        }
        return turn;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[^max..];
}
