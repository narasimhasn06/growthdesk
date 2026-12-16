using System.Threading.Channels;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Ai;

/// A customer message to label (and maybe answer), off the request path. Force: do it again even if done before.
public sealed record MessageAiJob(Guid WorkspaceId, Guid MessageId, bool Force = false);

/// In-memory queue between the inbox and MessageAiWorker. Bounded: when full, new jobs are dropped (those messages keep
/// no labels until someone presses "Ask AI again"), so a flood of messages can never build up AI cost.
public sealed class MessageAiQueue
{
    private readonly Channel<MessageAiJob> channel = Channel.CreateBounded<MessageAiJob>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryAdd(MessageAiJob job) => channel.Writer.TryWrite(job);
    public IAsyncEnumerable<MessageAiJob> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

/// Works through MessageAiQueue one message at a time, in the message's own workspace.
public sealed class MessageAiWorker(IServiceScopeFactory scopes, MessageAiQueue queue, ILogger<MessageAiWorker> log) : BackgroundService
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
                    await scope.ServiceProvider.GetRequiredService<MessageAiService>().AnalyzeAsync(job.MessageId, job.Force, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("AI analysis of message {Message} not saved: {Reason}", job.MessageId, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}

/// Labels a customer message, keeps the thread's summary up to date and puts a suggested reply in the approval queue.
/// The caller (MessageAiWorker, the start-up step) sets the workspace first.
public sealed class MessageAiService(CrmDb db, WorkspaceAccess access, MessageAnalyzer analyzer, TimeProvider clock,
    ILogger<MessageAiService> log)
{
    public const int MaxRequeue = 50;

    public async Task<MessageAnalysis?> AnalyzeAsync(Guid messageId, bool force, CancellationToken ct)
    {
        var message = await db.InboxMessages.FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (message is null || message.Direction != MessageDirection.In) return null;
        if (message.AiAt is not null && !force) return null;
        var conversation = await db.Conversations.FirstOrDefaultAsync(c => c.Id == message.ConversationId, ct);
        if (conversation is null) return null;
        var contact = await db.Contacts.AsNoTracking().FirstAsync(c => c.Id == message.ContactId, ct);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

        var lines = await db.InboxMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id && m.At <= message.At)
            .OrderByDescending(m => m.At).Take(AiPrompt.MaxThreadLines)
            .Select(m => new ThreadLine(m.Direction, m.Channel, m.Subject, m.Body))
            .ToListAsync(ct);
        lines.Reverse();
        var newestIn = await db.InboxMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id && m.Direction == MessageDirection.In)
            .OrderByDescending(m => m.At).Select(m => m.Id).FirstAsync(ct);
        var isLatest = newestIn == message.Id;
        var answered = await db.InboxMessages.AsNoTracking()
            .AnyAsync(m => m.ConversationId == conversation.Id && m.Direction == MessageDirection.Out && m.At > message.At, ct);
        var wantReply = analyzer.Enabled && ws.AiSuggestReplies && isLatest && !answered
            && conversation.Status == ConversationStatus.Open && contact.OptedOutAt is null;

        var input = new AnalysisInput(ws.Name, ws.Industry, ws.AiTone, message.Channel, lines, Names(contact), wantReply);
        var result = await analyzer.AnalyzeAsync(input, ct);
        var now = clock.GetUtcNow().UtcDateTime;

        message.AiCategory = result.Category;
        message.AiUrgency = result.Urgency;
        message.AiMood = result.Mood;
        message.AiBy = result.By;
        message.AiAt = now;
        if (isLatest)
        {
            // Day 10/11: the bot or the AI texter handed the thread to a person and nobody has answered yet (a reply from
            // the team clears NeedsHuman): the AI's view of this or a later message doesn't take that back
            var botHandoff = conversation.BotStage == BotStage.Staff && conversation.NeedsHuman && conversation.BotAt is not null;
            conversation.AiCategory = result.Category;
            conversation.AiUrgency = result.Urgency;
            conversation.AiMood = result.Mood;
            conversation.NeedsHuman = result.NeedsHuman || botHandoff;
            conversation.HumanReason = result.NeedsHuman || !botHandoff ? result.HumanReason : conversation.HumanReason;
            conversation.AiBy = result.By;
            conversation.AiAt = now;
            if (result.Summary is not null)
            {
                conversation.Summary = result.Summary;
                conversation.SummaryAt = now;
            }
            if (result.Reply is not null && wantReply)
            {
                await SupersedeAsync(conversation.Id, "Replaced by a newer suggestion.", ct);
                db.ReplyDrafts.Add(new ReplyDraft
                {
                    ConversationId = conversation.Id, ContactId = contact.Id, ForMessageId = message.Id, Channel = message.Channel,
                    Body = result.Reply, CreatedAt = now, Model = Cut($"{analyzer.Provider} {analyzer.Model}".Trim(), 80),
                });
            }
            else if (result.NeedsHuman)
            {
                await SupersedeAsync(conversation.Id, "The AI now says a person should answer.", ct);
            }
        }
        await db.SaveChangesAsync(ct);
        log.LogInformation("AI {By} labels for message {Message} in {Workspace}: {Category}, {Urgency}, {Mood}{Human}{Draft}",
            result.By, message.Id, ws.Slug, result.Category, result.Urgency, result.Mood,
            result.NeedsHuman ? ", needs a person" : "", result.Reply is not null && wantReply ? ", draft queued" : "");
        return result;
    }

    /// Pending drafts of a conversation become Superseded (a newer message, a reply from the team, an opt-out).
    /// Saving is left to the caller. A draft already approved in memory but not yet saved is left alone.
    public async Task<int> SupersedeAsync(Guid conversationId, string why, CancellationToken ct) =>
        await SupersedeDraftsAsync(db, conversationId, why, clock.GetUtcNow().UtcDateTime, ct);

    internal static async Task<int> SupersedeDraftsAsync(CrmDb db, Guid conversationId, string why, DateTime now, CancellationToken ct)
    {
        var pending = await db.ReplyDrafts.Where(d => d.ConversationId == conversationId && d.Status == DraftStatus.Pending).ToListAsync(ct);
        var count = 0;
        foreach (var d in pending.Where(d => d.Status == DraftStatus.Pending))
        {
            d.Status = DraftStatus.Superseded;
            d.Note = Cut(why, 200);
            d.ReviewedAt = now;
            count++;
        }
        return count;
    }

    /// The latest customer message of each open thread that is waiting for the team (up to MaxRequeue, newest first):
    /// what "Analyse waiting threads" sends to the AI again, for example after adding an API key.
    public async Task<List<Guid>> WaitingMessagesAsync(CancellationToken ct)
    {
        var ids = await db.Conversations.AsNoTracking()
            .Where(c => c.Status == ConversationStatus.Open && c.LastDirection == MessageDirection.In)
            .OrderByDescending(c => c.LastMessageAt).Take(MaxRequeue)
            .Select(c => db.InboxMessages.Where(m => m.ConversationId == c.Id && m.Direction == MessageDirection.In)
                .OrderByDescending(m => m.At).Select(m => (Guid?)m.Id).FirstOrDefault())
            .ToListAsync(ct);
        return ids.Where(id => id is not null).Select(id => id!.Value).ToList();
    }

    /// First name first (it is the one put back into drafts), then the last name and the full name. Placeholders
    /// such as "Unknown" are not names.
    internal static List<string> Names(Contact c)
    {
        var first = c.FirstName is "Unknown" or "Website visitor" ? "" : c.FirstName.Trim();
        var last = c.LastName.Trim();
        var names = new List<string> { first, last };
        if (first.Length > 0 && last.Length > 0) names.Add($"{first} {last}");
        return names;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
