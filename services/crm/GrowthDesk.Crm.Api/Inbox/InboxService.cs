using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Bot;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Inbox;

/// The unified inbox (Day 6): every inbound message lands in the one conversation its contact has, whatever the
/// channel; replies go out through the Day 5 send check and outbox, so consent and texting hours still decide.
/// The caller sets the workspace (WorkspaceAccess) first.
/// Day 8: every inbound message is queued for AI labels (MessageAiQueue), and any new message or reply makes the
/// thread's waiting AI drafts out of date.
/// Day 10: on WhatsApp and Telegram the workspace's menu bot (Bot/BotScript.cs) may answer first; its reply goes
/// through the same send check, and the outbox is woken so it leaves within seconds.
/// Day 11: elsewhere on SMS, WhatsApp and Telegram, a reply from a new lead the AI texter is qualifying goes to the
/// texter (TexterQueue) instead of the AI labels; the texter hands it to the AI if a person must take over.
public sealed class InboxService(CrmDb db, WorkspaceAccess access, ConsentService consent, TimeProvider clock,
    MessageAiQueue aiQueue, TexterQueue texterQueue, OutboxSignal outbox, ILogger<InboxService> log)
{
    public const string ChatVisitorPrefix = "visitor:";

    // ---- inbound ----

    /// Files one inbound message: finds (or creates) the contact, applies an opt-out keyword to every channel,
    /// and adds the message to the contact's conversation. A provider retry (same channel and message id) is a Duplicate.
    /// For web chat the caller passes the contact when the visitor already has one.
    public async Task<InboundResult> ReceiveAsync(Workspace ws, InboundMessage m, Contact? known, CancellationToken ct)
    {
        if (!ChannelMap.TryParse(m.Channel, out var channel)) return new("Ignored", "Unknown channel.");
        var body = (m.Body ?? "").Trim();
        var subject = InboxText.CutOrNull(m.Subject, 200);
        if (body.Length == 0 && subject is null) return new("Ignored", "Empty message.");
        if (body.Length > 4000) body = body[..3999] + "…";
        var externalId = InboxText.CutOrNull(m.ExternalId, 120);

        if (externalId is not null && await db.InboxMessages.AsNoTracking()
                .AnyAsync(x => x.Channel == channel && x.ExternalId == externalId, ct))
            return new("Duplicate", "This message was received before (a webhook retry).");

        var now = Now();
        var at = m.At is { } given && given <= now.AddMinutes(5) && given > now.AddDays(-30) ? ToUtc(given) : now;

        (Contact? contact, bool isNew) = known is not null ? (known, false) : await FindOrCreateContactAsync(ws, channel, m, ct);
        if (contact is null) return new("Ignored", $"No {ChannelMap.Name(channel)} address to file it under.");

        var optedOut = false;
        if (ChannelMap.ToConsent(channel) is { } consentChannel && ConsentKeywords.IsOptOut(body))
        {
            consent.OptOut(contact, consentChannel, $"Replied \"{InboxText.Cut(body, 20)}\" ({ChannelMap.Name(channel)})",
                externalId is null ? null : $"Message id {externalId}", "Keyword (inbox)", at);
            await consent.BlockWaitingAsync(contact.Id, ct);
            optedOut = true;
        }

        var conversation = await GetOrCreateConversationAsync(contact, ct);
        var wasClosed = conversation.Status == ConversationStatus.Closed;
        var message = new InboxMessage
        {
            ConversationId = conversation.Id, ContactId = contact.Id, Direction = MessageDirection.In, Channel = channel,
            Subject = subject, Body = body, Status = MessageStatus.Received, ExternalId = externalId, At = at, StatusAt = at,
            By = InboxText.Cut($"{contact.FirstName} {contact.LastName}".Trim(), 256),
            Detail = optedOut ? "Opt-out keyword: every channel withdrawn" : null,
        };
        db.InboxMessages.Add(message);
        Touch(conversation, message);
        conversation.Unread++;
        conversation.Status = ConversationStatus.Open;
        if (conversation.LastInboundAt is null || at > conversation.LastInboundAt) conversation.LastInboundAt = at;
        contact.UpdatedAt = now;

        // Day 8: a waiting AI draft answered the previous message, so it is out of date now. An opt-out needs no AI:
        // it is labelled here and nobody should answer it.
        await MessageAiService.SupersedeDraftsAsync(db, conversation.Id,
            optedOut ? "They opted out." : "A newer message came in.", now, ct);
        if (optedOut)
        {
            message.AiCategory = conversation.AiCategory = MessageCategory.OptOut;
            message.AiUrgency = conversation.AiUrgency = InboxUrgency.Low;
            message.AiMood = conversation.AiMood = MessageMood.Neutral;
            message.AiBy = conversation.AiBy = MessageAnalyzer.ByRules;
            message.AiAt = conversation.AiAt = now;
            conversation.NeedsHuman = false;
            conversation.HumanReason = null;
        }

        // Day 10: the menu bot answers first where the workspace has it on. A thread it answered needs no AI;
        // a thread it hands to a person (or one it stays out of) gets the AI's labels and summary as before.
        BotTurn? turn = null;
        var botQueued = false;
        if (!optedOut && contact.OptedOutAt is null && BotScript.Runs(ws, channel))
        {
            turn = BotScript.Next(ws, new BotContext(conversation.BotStage, conversation.BotLanguage, conversation.BotMisses,
                conversation.BotAt, wasClosed), body, MessageAiService.Names(contact)[0], now);
            if (turn is not null) botQueued = await ApplyBotTurnAsync(conversation, contact, channel, message, turn, now, ct);
        }
        // Day 11: the AI texter, where the menu bot isn't running and no person has the thread.
        Guid? texterLead = null;
        if (!optedOut && contact.OptedOutAt is null && !isNew && !BotScript.Runs(ws, channel) && TexterRules.Runs(ws, channel)
            && conversation.BotStage != BotStage.Staff)
            texterLead = await TexterService.FindLeadAsync(db, contact.Id, now, ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two copies of the same webhook arrived together; the other one was saved first.
            db.ChangeTracker.Clear();
            return new("Duplicate", "This message was received at the same moment by another request.");
        }
        var toTexter = texterLead is { } leadId && texterQueue.TryAdd(new TexterJob(ws.Id, message.Id, leadId));
        if (!optedOut && (turn is null || turn.Handoff) && !toTexter) aiQueue.TryAdd(new MessageAiJob(ws.Id, message.Id));
        if (botQueued) outbox.Wake();
        log.LogInformation("Inbox {Workspace}: {Channel} message {Id} filed for contact {Contact}{New}{OptOut}{Bot}",
            ws.Slug, channel, message.Id, contact.Id, isNew ? " (new contact)" : "", optedOut ? " (opt-out keyword)" : "",
            turn is not null ? (turn.Handoff ? $" (bot: {turn.Choice}, handed to staff)" : $" (bot: {turn.Choice})")
            : toTexter ? " (to the AI texter)" : "");
        return new("Added", optedOut ? "Opt-out keyword: every channel withdrawn." : isNew ? "New contact created." : "Added to their conversation.",
            conversation.Id, contact.Id, message.Id, isNew, optedOut);
    }

    /// The contact this person already is in the workspace, matched by the address the channel gives us,
    /// or a new contact (source "Inbox: WhatsApp", tag "inbox") when they are new.
    private async Task<(Contact? Contact, bool IsNew)> FindOrCreateContactAsync(Workspace ws, MessageChannel channel,
        InboundMessage m, CancellationToken ct)
    {
        string? email = null, phone = null, chatId = null;
        switch (channel)
        {
            case MessageChannel.Email:
                email = IntakeService.CleanEmail(m.From);
                if (email is null) return (null, false);
                break;
            case MessageChannel.Sms:
            case MessageChannel.WhatsApp:
                phone = PhoneNumbers.Normalize(m.From, ws.DefaultCountry);
                if (phone is null) return (null, false);
                break;
            case MessageChannel.Telegram:
                chatId = InboxText.CutOrNull(m.From, 32);
                if (chatId is null) return (null, false);
                phone = PhoneNumbers.Normalize(m.SharedPhone, ws.DefaultCountry);
                break;
            case MessageChannel.WebChat:
                email = IntakeService.CleanEmail(m.From);   // a visitor who gave an email; else a new contact
                break;
        }

        Contact? found = null;
        if (chatId is not null) found = await db.Contacts.FirstOrDefaultAsync(c => c.TelegramChatId == chatId, ct);
        if (found is null && email is not null) found = await db.Contacts.FirstOrDefaultAsync(c => c.Email == email, ct);
        if (found is null && phone is not null)
            found = await db.Contacts.Where(c => c.Phone == phone).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        if (found is not null)
        {
            if (chatId is not null && found.TelegramChatId is null) found.TelegramChatId = chatId;   // link the chat
            return (found, false);
        }

        var (first, last) = InboxText.SplitName(m.FromName);
        if (first == "Unknown" && email is not null)
        {
            var bits = email.Split('@')[0].Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length > 0) (first, last) = InboxText.SplitName(string.Join(' ', bits.Take(2)));
        }
        if (first == "Unknown" && channel == MessageChannel.WebChat) first = "Website visitor";
        var now = Now();
        var contact = new Contact
        {
            FirstName = first, LastName = last, Email = email, Phone = phone, TelegramChatId = chatId,
            Source = InboxText.Cut($"Inbox: {ChannelMap.Name(channel)}", 40), Tags = ["inbox"], CreatedAt = now, UpdatedAt = now,
        };
        db.Contacts.Add(contact);
        return (contact, true);
    }

    /// Saves the bot's place in the thread and queues its reply like any reply: the send check decides, with the
    /// customer's message just now opening the 24-hour window. A reply the bot handled leaves the thread read;
    /// a handoff flags it for a person. Saving is left to the caller. True when the reply may leave now.
    private async Task<bool> ApplyBotTurnAsync(Conversation conversation, Contact contact, MessageChannel channel,
        InboxMessage message, BotTurn turn, DateTime now, CancellationToken ct)
    {
        conversation.BotStage = turn.Stage;
        conversation.BotLanguage = turn.Language;
        conversation.BotMisses = turn.Misses;
        conversation.BotAt = now;
        if (turn.Handoff)
        {
            conversation.NeedsHuman = true;
            conversation.HumanReason = InboxText.Cut(turn.HumanReason ?? "Handed to staff by the bot.", 200);
        }
        if (turn.Reply is null) return false;
        return await QueueAutoReplyAsync(conversation, contact, message, turn.Reply, BotScript.By, !turn.Handoff, ct);
    }

    /// An automatic answer to one customer message (Day 10 bot, Day 11 texter), on the message's channel. It goes
    /// through the send check like any reply, with that message opening the 24-hour window, and is dated just after it.
    /// markRead: the answer dealt with the message, so it no longer counts as unread. Saving is left to the caller.
    /// True when it may leave now (the caller wakes the outbox after saving).
    public async Task<bool> QueueAutoReplyAsync(Conversation conversation, Contact contact, InboxMessage answering, string body,
        string by, bool markRead, CancellationToken ct)
    {
        var now = Now();
        var consentChannel = ChannelMap.ToConsent(answering.Channel)!.Value;
        var (check, _, _) = await consent.CheckAsync(contact, consentChannel, now, ct, answering.At);
        var replyAt = (answering.At > now ? answering.At : now).AddMilliseconds(1);   // after the message it answers
        var outbound = NewOutbound(contact, consentChannel, body, null, by, check, replyAt);
        db.Outbound.Add(outbound);
        Mirror(outbound, conversation);
        if (markRead && conversation.Unread > 0) conversation.Unread--;   // answered, nothing for the team to read
        return check.Verdict == SendVerdict.Allowed;
    }

    // ---- outbound ----

    /// A team member's reply. Web chat goes straight to the open widget; every other channel goes through the
    /// send check (consent, the reply window, texting hours) and the outbox, exactly like Day 5's messages.
    public async Task<(InboxMessage Message, SendDecision Decision)> ReplyAsync(Conversation conversation, Contact contact,
        MessageChannel channel, string body, string? subject, string by, CancellationToken ct)
    {
        var now = Now();
        // Day 8: once the team has answered, the thread's waiting AI drafts are out of date (an approved draft is no
        // longer Pending in memory, so it is left alone).
        await MessageAiService.SupersedeDraftsAsync(db, conversation.Id, "The team replied.", now, ct);
        conversation.NeedsHuman = false;
        conversation.HumanReason = null;
        // Day 10: a person answering on WhatsApp or Telegram takes the thread from the bot until it is closed
        if (channel is MessageChannel.WhatsApp or MessageChannel.Telegram) conversation.BotStage = BotStage.Staff;
        // Day 11: and from the AI texter, on any channel, until someone hands it back
        foreach (var asking in await db.Leads.Where(l => l.ContactId == contact.Id && l.Qualify == QualifyStatus.Asking).ToListAsync(ct))
        {
            asking.Qualify = QualifyStatus.HandedOver;
            asking.QualifyReason = "A team member replied.";
            asking.QualifyAt = now;
        }
        if (channel == MessageChannel.WebChat)
        {
            var open = await OpenChatAsync(contact.Id, now, ct);
            var decision = open
                ? new SendDecision(SendVerdict.Allowed, "Shown in their chat window.", null)
                : new SendDecision(SendVerdict.Blocked, "They have no web chat open in the last 24 hours.", null);
            var chat = new InboxMessage
            {
                ConversationId = conversation.Id, ContactId = contact.Id, Direction = MessageDirection.Out, Channel = channel,
                Body = body, At = now, StatusAt = now, By = InboxText.Cut(by, 256),
                Status = open ? MessageStatus.Sent : MessageStatus.Blocked, Detail = open ? null : decision.Reason,
            };
            db.InboxMessages.Add(chat);
            Touch(conversation, chat);
            conversation.Unread = 0;
            await db.SaveChangesAsync(ct);
            return (chat, decision);
        }

        var consentChannel = ChannelMap.ToConsent(channel)!.Value;
        var lastIn = await consent.LastInboundAsync(contact.Id, consentChannel, ct);
        var (check, _, _) = await consent.CheckAsync(contact, consentChannel, now, ct, lastIn);
        var outbound = NewOutbound(contact, consentChannel, body, subject, by, check, now);
        db.Outbound.Add(outbound);
        var message = Mirror(outbound, conversation);
        conversation.Unread = 0;
        await db.SaveChangesAsync(ct);
        if (check.Verdict == SendVerdict.Allowed) outbox.Wake();   // Day 10: leaves within seconds, not at the next poll
        return (message, check);
    }

    /// The outbox row for a message that has passed (or failed) the send check.
    public static OutboundMessage NewOutbound(Contact contact, ConsentChannel channel, string body, string? subject, string by,
        SendDecision decision, DateTime now) => new()
    {
        ContactId = contact.Id, Channel = channel, Body = body, Subject = subject, CreatedAt = now, CreatedBy = InboxText.Cut(by, 256),
        Status = decision.Verdict switch
        {
            SendVerdict.Allowed => OutboundStatus.Queued,
            SendVerdict.Deferred => OutboundStatus.Deferred,
            _ => OutboundStatus.Blocked,
        },
        NotBefore = decision.NotBeforeUtc ?? now,
        Outcome = decision.Verdict == SendVerdict.Allowed ? null : InboxText.Cut(decision.Reason, 200),
        DoneAt = decision.Verdict == SendVerdict.Blocked ? now : null,
    };

    /// Puts an outbox message (Day 5's test messages too) into the contact's conversation, so the thread shows
    /// everything sent, waiting or refused. Saving is left to the caller.
    public async Task<InboxMessage?> AttachAsync(OutboundMessage outbound, Contact contact, CancellationToken ct)
    {
        if (outbound.InboxMessageId is not null || ChannelMap.ToMessage(outbound.Channel) is null) return null;   // calls stay out
        var conversation = await GetOrCreateConversationAsync(contact, ct);
        return Mirror(outbound, conversation);
    }

    /// After the outbox worker sent, deferred, blocked or failed a message: the conversation copy follows it.
    public async Task SyncAsync(OutboundMessage outbound, Contact? contact, CancellationToken ct)
    {
        InboxMessage? message = null;
        if (outbound.InboxMessageId is { } id) message = await db.InboxMessages.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (message is null)
        {
            if (contact is not null) await AttachAsync(outbound, contact, ct);
            return;
        }
        message.Status = ChannelMap.FromOutbox(outbound.Status);
        message.Detail = InboxText.CutOrNull(outbound.Outcome, 200);
        message.ExternalId ??= outbound.ExternalId;
        message.StatusAt = Now();
    }

    private InboxMessage Mirror(OutboundMessage outbound, Conversation conversation)
    {
        var message = new InboxMessage
        {
            ConversationId = conversation.Id, ContactId = outbound.ContactId, Direction = MessageDirection.Out,
            Channel = ChannelMap.ToMessage(outbound.Channel)!.Value, Subject = outbound.Subject, Body = outbound.Body,
            Status = ChannelMap.FromOutbox(outbound.Status), Detail = InboxText.CutOrNull(outbound.Outcome, 200),
            OutboundId = outbound.Id, At = outbound.CreatedAt, StatusAt = outbound.CreatedAt, By = outbound.CreatedBy,
        };
        outbound.InboxMessageId = message.Id;
        db.InboxMessages.Add(message);
        Touch(conversation, message);
        return message;
    }

    // ---- receipts ----

    /// A delivery receipt (Twilio status callback, WhatsApp statuses) for one of our messages. Only moves forward.
    public async Task<bool> ApplyStatusAsync(InboxMessage message, MessageStatus status, string? detail, CancellationToken ct)
    {
        if (!ChannelMap.IsProgress(message.Status, status)) return false;
        message.Status = status;
        message.StatusAt = Now();
        if (status == MessageStatus.Failed) message.Detail = InboxText.CutOrNull(detail, 200) ?? "The provider could not deliver it.";
        if (message.OutboundId is { } oid && status == MessageStatus.Failed
            && await db.Outbound.FirstOrDefaultAsync(o => o.Id == oid, ct) is { } outbound)
        {
            outbound.Status = OutboundStatus.Failed;
            outbound.Outcome = message.Detail;
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---- shared ----

    public async Task<Conversation> GetOrCreateConversationAsync(Contact contact, CancellationToken ct)
    {
        var tracked = db.ChangeTracker.Entries<Conversation>().Select(e => e.Entity).FirstOrDefault(c => c.ContactId == contact.Id);
        if (tracked is not null) return tracked;
        var conversation = await db.Conversations.FirstOrDefaultAsync(c => c.ContactId == contact.Id, ct);
        if (conversation is not null) return conversation;
        var now = Now();
        conversation = new Conversation
        {
            ContactId = contact.Id, CreatedAt = now, LastMessageAt = now, AssignedMemberId = access.SeatMemberId ?? contact.OwnerMemberId,
        };
        db.Conversations.Add(conversation);
        return conversation;
    }

    /// Has this person had the chat widget open in the last 24 hours?
    public Task<bool> OpenChatAsync(Guid contactId, DateTime now, CancellationToken ct) =>
        db.ChatSessions.AsNoTracking().AnyAsync(s => s.ContactId == contactId && s.LastSeenAt > now.AddHours(-24), ct);

    private static void Touch(Conversation c, InboxMessage m)
    {
        if (m.At < c.LastMessageAt && c.LastPreview.Length > 0) return;   // an older message (seed, late webhook)
        c.LastMessageAt = m.At;
        c.LastPreview = InboxText.Preview(m.Subject, m.Body);
        c.LastDirection = m.Direction;
        c.LastChannel = m.Channel;
    }

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    private static DateTime ToUtc(DateTime d) => d.Kind switch
    {
        DateTimeKind.Utc => d,
        DateTimeKind.Local => d.ToUniversalTime(),
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc),
    };
}
