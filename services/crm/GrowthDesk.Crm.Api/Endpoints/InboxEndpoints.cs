using System.Security.Claims;
using System.Security.Cryptography;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ConversationRow(Guid Id, Guid ContactId, string ContactName, string? Company, string Status,
    string LastChannel, string LastDirection, string LastPreview, DateTime LastMessageAt, DateTime? LastInboundAt, int Unread,
    Guid? AssignedMemberId, string? AssignedTo, string? Temperature, int? Score, bool OptedOut, IReadOnlyList<string> Channels,
    Guid? LeadId, Guid? StageId, string? StageName, string? StageKind, string Urgency, string UrgencyReason,
    string? AiUrgency, string? AiCategory, string? AiMood, bool NeedsHuman, string? HumanReason, bool HasDraft,
    string? BotStage = null, string? BotLanguage = null);   // Day 10: Menu or Staff, "en" or "ar"
public sealed record ConversationList(IReadOnlyList<ConversationRow> Items, int Total, int Unread);
public sealed record InboxMessageView(Guid Id, string Direction, string Channel, string? Subject, string Body, string Status,
    string? Detail, DateTime At, DateTime? StatusAt, string By,
    string? AiCategory = null, string? AiUrgency = null, string? AiMood = null, string? AiBy = null);
public sealed record ReplyOption(string Channel, string Verdict, string Reason, DateTime? NotBefore);
public sealed record ConversationContact(Guid Id, string Name, string? Email, string? Phone, bool TelegramLinked,
    string? Company, string Source, IReadOnlyList<string> Tags, bool OptedOut);
public sealed record DraftView(Guid Id, Guid ConversationId, Guid? ForMessageId, string Channel, string Body, string Status,
    string Model, DateTime CreatedAt, string? ReviewedBy, DateTime? ReviewedAt, string? Note, Guid? CallId = null, string? Subject = null,
    string? Check = null, string? CheckedBy = null, string? CheckNote = null);
/// Day 8: the AI's view of the thread. Enabled: a provider is set; Provider: "Gemini", "Claude" or "".
public sealed record ConversationAi(bool Enabled, string Provider, string? Summary, DateTime? SummaryAt, string? By, DateTime? At,
    DraftView? Draft);
public sealed record ConversationView(ConversationRow Conversation, ConversationContact Contact,
    IReadOnlyList<InboxMessageView> Messages, IReadOnlyList<ReplyOption> ReplyOptions, ConversationAi Ai);
public sealed record ReplyBody(string? Channel, string? Body, string? Subject);
public sealed record ReplyResult(InboxMessageView Message, string Verdict, string Reason, DateTime? NotBefore);
public sealed record ConversationStatusBody(string? Status);
public sealed record ConversationAssignBody(Guid? MemberId);
public sealed record InboxChannelRow(Guid Id, string Channel, string Address, string Label, bool Active, DateTime CreatedAt);
public sealed record InboxChannelBody(string? Address, string? Label, bool? Active);
public sealed record SimulateBody(string? Channel, string? From, string? Name, string? Text, string? Subject);

/// Day 6: the unified inbox's API, used by Day 7's inbox screen. One conversation per contact; a seat sees the
/// conversations of its own contacts and those assigned to it; a viewer reads only.
public static class InboxEndpoints
{
    public static void MapInboxEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/inbox/conversations", List);
        w.MapGet("/inbox/conversations/{id:guid}", Get);
        w.MapPost("/inbox/conversations/{id:guid}/reply", Reply);
        w.MapPost("/inbox/conversations/{id:guid}/read", MarkRead);
        w.MapPut("/inbox/conversations/{id:guid}/status", SetStatus);
        w.MapPut("/inbox/conversations/{id:guid}/assignee", Assign);
        w.MapGet("/contacts/{id:guid}/conversation", ForContact);
        w.MapPost("/contacts/{id:guid}/conversation", StartForContact);
        w.MapGet("/inbox/channels", Channels);
        w.MapPut("/inbox/channels/{channel}", SaveChannel);
        w.MapPost("/inbox/simulate", Simulate);
    }

    // ---- conversations ----

    private static async Task<IResult> List(CrmDb db, TimeProvider clock, string? status, string? channel, bool? unread,
        string? search, Guid? stageId, string? urgency, string? review, int? take, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var q = db.Conversations.AsNoTracking();
        if (string.IsNullOrWhiteSpace(status) || status.Equals("open", StringComparison.OrdinalIgnoreCase))
            q = q.Where(c => c.Status == ConversationStatus.Open);
        else if (status.Equals("closed", StringComparison.OrdinalIgnoreCase))
            q = q.Where(c => c.Status == ConversationStatus.Closed);
        else if (!status.Equals("all", StringComparison.OrdinalIgnoreCase))
            return CrmResults.Invalid("status", "Use open, closed or all.");
        if (!string.IsNullOrWhiteSpace(channel))
        {
            if (!ChannelMap.TryParse(channel, out var ch)) return CrmResults.Invalid("channel", "Use Email, Sms, WhatsApp, Telegram or WebChat.");
            q = q.Where(c => db.InboxMessages.Any(m => m.ConversationId == c.Id && m.Channel == ch));
        }
        if (unread == true) q = q.Where(c => c.Unread > 0);
        if (stageId is { } sid) q = q.Where(c => c.Contact!.Leads.Any(l => l.StageId == sid));
        if (!string.IsNullOrWhiteSpace(urgency))
        {
            if (!Enum.TryParse<InboxUrgency>(urgency, true, out var u) || !Enum.IsDefined(u))
                return CrmResults.Invalid("urgency", "Use High, Normal or Low.");
            // The same rule as UrgencyRules.Of, written so the database can filter by it.
            var cutoff = now.AddMinutes(-UrgencyRules.HighAfterMinutes);
            q = u switch
            {
                InboxUrgency.High => q.Where(c => c.Status == ConversationStatus.Open && c.LastDirection == MessageDirection.In
                    && c.Contact!.OptedOutAt == null && (c.LastMessageAt <= cutoff
                        || c.Contact.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Hot))),
                InboxUrgency.Normal => q.Where(c => c.Status == ConversationStatus.Open && c.LastDirection == MessageDirection.In
                    && c.Contact!.OptedOutAt == null && c.LastMessageAt > cutoff
                    && !c.Contact.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Hot)),
                _ => q.Where(c => !(c.Status == ConversationStatus.Open && c.LastDirection == MessageDirection.In
                    && c.Contact!.OptedOutAt == null)),
            };
        }
        // Day 8: threads with an AI draft waiting for approval, or flagged for a person
        if (!string.IsNullOrWhiteSpace(review))
        {
            if (review.Equals("draft", StringComparison.OrdinalIgnoreCase))
                q = q.Where(c => db.ReplyDrafts.Any(d => d.ConversationId == c.Id && d.Status == DraftStatus.Pending));
            else if (review.Equals("human", StringComparison.OrdinalIgnoreCase))
                q = q.Where(c => c.NeedsHuman);
            else return CrmResults.Invalid("review", "Use draft or human.");
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim().Replace("%", "").Replace("_", "")}%";
            q = q.Where(c => EF.Functions.ILike(c.Contact!.FirstName + " " + c.Contact.LastName, s)
                || EF.Functions.ILike(c.Contact.Email ?? "", s) || EF.Functions.ILike(c.Contact.Phone ?? "", s)
                || EF.Functions.ILike(c.LastPreview, s));
        }
        var total = await q.CountAsync(ct);
        var unreadCount = await q.CountAsync(c => c.Unread > 0, ct);
        var ids = await q.OrderByDescending(c => c.LastMessageAt).Take(Math.Clamp(take ?? 50, 1, 200)).Select(c => c.Id).ToListAsync(ct);
        return Results.Ok(new ConversationList(await RowsAsync(db, ids, now, ct), total, unreadCount));
    }

    /// The list rows, newest first, with each contact's top lead (the hottest open one, else the latest), its stage,
    /// the channels used in the thread and the Day 7 urgency.
    internal static async Task<List<ConversationRow>> RowsAsync(CrmDb db, List<Guid> ids, DateTime nowUtc, CancellationToken ct)
    {
        var raw = await db.Conversations.AsNoTracking().Where(c => ids.Contains(c.Id)).Select(c => new
        {
            c.Id, c.ContactId, c.Contact!.FirstName, c.Contact.LastName, c.Contact.Company, c.Status, c.LastChannel,
            c.LastDirection, c.LastPreview, c.LastMessageAt, c.LastInboundAt, c.Unread, c.AssignedMemberId,
            AssignedTo = db.Members.Where(m => m.Id == c.AssignedMemberId).Select(m => m.DisplayName).FirstOrDefault(),
            Top = c.Contact.Leads.OrderBy(l => l.Stage!.Kind == StageKind.Open ? 0 : 1).ThenByDescending(l => l.Score)
                .ThenByDescending(l => l.UpdatedAt)
                .Select(l => new { l.Id, l.Temperature, l.Score, l.StageId, StageName = l.Stage!.Name, l.Stage!.Kind }).FirstOrDefault(),
            OptedOut = c.Contact.OptedOutAt != null,
            Channels = db.InboxMessages.Where(m => m.ConversationId == c.Id).Select(m => m.Channel).Distinct().ToList(),
            c.AiUrgency, c.AiCategory, c.AiMood, c.NeedsHuman, c.HumanReason, c.BotStage, c.BotLanguage,
            HasDraft = db.ReplyDrafts.Any(d => d.ConversationId == c.Id && d.Status == DraftStatus.Pending),
        }).ToListAsync(ct);
        return raw.OrderByDescending(r => r.LastMessageAt).Select(r =>
        {
            var open = r.Top is { Kind: StageKind.Open } ? r.Top : null;
            var (urgency, why) = UrgencyRules.Of(r.Status, r.LastDirection, r.LastMessageAt, open?.Temperature, r.OptedOut, nowUtc);
            return new ConversationRow(r.Id, r.ContactId,
                $"{r.FirstName} {r.LastName}".Trim(), r.Company, r.Status.ToString(), r.LastChannel.ToString(), r.LastDirection.ToString(),
                r.LastPreview, r.LastMessageAt, r.LastInboundAt, r.Unread, r.AssignedMemberId, r.AssignedTo,
                open?.Temperature.ToString(), open?.Score, r.OptedOut,
                r.Channels.OrderBy(c => c).Select(c => c.ToString()).ToList(),
                r.Top?.Id, r.Top?.StageId, r.Top?.StageName, r.Top?.Kind.ToString(), urgency.ToString(), why,
                r.AiUrgency?.ToString(), r.AiCategory?.ToString(), r.AiMood?.ToString(), r.NeedsHuman, r.HumanReason, r.HasDraft,
                r.BotStage?.ToString(), r.BotLanguage);
        }).ToList();
    }

    private static async Task<IResult> Get(Guid id, CrmDb db, InboxService inbox, ConsentService consent, MessageAnalyzer analyzer,
        TimeProvider clock, CancellationToken ct)
    {
        var view = await ViewAsync(id, db, inbox, consent, analyzer, clock, ct);
        return view is null ? CrmResults.NotFound("Conversation") : Results.Ok(view);
    }

    internal static async Task<ConversationView?> ViewAsync(Guid id, CrmDb db, InboxService inbox, ConsentService consent,
        MessageAnalyzer analyzer, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await RowsAsync(db, [id], now, ct);
        if (rows.Count == 0) return null;
        var c = await db.Contacts.AsNoTracking().FirstAsync(x => x.Id == rows[0].ContactId, ct);
        var messages = (await db.InboxMessages.AsNoTracking().Where(m => m.ConversationId == id)
            .OrderByDescending(m => m.At).Take(100)
            .ToListAsync(ct)).Select(ToView).ToList();
        messages.Reverse();

        var options = new List<ReplyOption>();
        foreach (var ch in new[] { MessageChannel.Email, MessageChannel.Sms, MessageChannel.WhatsApp, MessageChannel.Telegram })
        {
            var cc = ChannelMap.ToConsent(ch)!.Value;
            var (d, _, _) = await consent.CheckNowAsync(c, cc, now, ct);   // Day 15: "their call" when a call opened the window
            options.Add(new ReplyOption(ch.ToString(), d.Verdict.ToString(), d.Reason, d.NotBeforeUtc));
        }
        var chatOpen = await inbox.OpenChatAsync(c.Id, now, ct);
        options.Add(new ReplyOption(nameof(MessageChannel.WebChat), chatOpen ? "Allowed" : "Blocked",
            chatOpen ? "Their chat window was open in the last 24 hours." : "They have no web chat open in the last 24 hours.", null));

        var thread = await db.Conversations.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Summary, x.SummaryAt, x.AiBy, x.AiAt }).FirstAsync(ct);
        var draft = await db.ReplyDrafts.AsNoTracking().Where(d => d.ConversationId == id && d.Status == DraftStatus.Pending)
            .OrderByDescending(d => d.CreatedAt).FirstOrDefaultAsync(ct);
        return new ConversationView(rows[0],
            new ConversationContact(c.Id, $"{c.FirstName} {c.LastName}".Trim(), c.Email, c.Phone, c.TelegramChatId is not null,
                c.Company, c.Source, c.Tags, c.OptedOutAt is not null),
            messages, options,
            // Summaries saved before the Day 8 fix can still say "[customer]"
            new ConversationAi(analyzer.Enabled, analyzer.Provider, PiiMask.UnmaskForTeam(thread.Summary, c.FirstName),
                thread.SummaryAt, thread.AiBy, thread.AiAt,
                draft is null ? null : ToDraftView(draft)));
    }

    internal static DraftView ToDraftView(ReplyDraft d) => new(d.Id, d.ConversationId, d.ForMessageId, d.Channel.ToString(), d.Body,
        d.Status.ToString(), d.Model, d.CreatedAt, d.ReviewedBy, d.ReviewedAt, d.Note, d.CallId, d.Subject,
        d.Check?.ToString(), d.CheckedBy, d.CheckNote);

    private static async Task<IResult> Reply(Guid id, ReplyBody req, CrmDb db, WorkspaceAccess access, InboxService inbox,
        IAuditLog audit, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (conversation is null) return CrmResults.NotFound("Conversation");
        var contact = await db.Contacts.FirstAsync(x => x.Id == conversation.ContactId, ct);

        MessageChannel channel;
        if (string.IsNullOrWhiteSpace(req.Channel)) channel = conversation.LastChannel;   // answer where they last wrote
        else if (!ChannelMap.TryParse(req.Channel, out channel))
            return CrmResults.Invalid("channel", "Choose Email, Sms, WhatsApp, Telegram or WebChat.");
        var body = req.Body?.Trim() ?? "";
        var max = InboxText.MaxBody(channel);
        if (body.Length < 1 || body.Length > max) return CrmResults.Invalid("body", $"Write a message of up to {max:N0} characters.");
        string? subject = null;
        if (channel == MessageChannel.Email)
        {
            subject = req.Subject?.Trim();
            if (string.IsNullOrEmpty(subject)) subject = await ReplySubjectAsync(db, id, ct);
            if (subject is { Length: > 200 }) return CrmResults.Invalid("subject", "Use up to 200 characters.");
        }

        var (message, decision) = await inbox.ReplyAsync(conversation, contact, channel, body, subject, Who(user), ct);
        await audit.WriteAsync("Reply", "Conversation", id.ToString(), $"{access.AuditTag} {channel} {message.Status}");
        return Results.Ok(new ReplyResult(ToView(message), decision.Verdict.ToString(), decision.Reason, decision.NotBeforeUtc));
    }

    /// "Re: " and the subject of the thread's latest email, or null when no email in it had a subject.
    internal static async Task<string?> ReplySubjectAsync(CrmDb db, Guid conversationId, CancellationToken ct)
    {
        var last = await db.InboxMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.Channel == MessageChannel.Email && m.Subject != null)
            .OrderByDescending(m => m.At).Select(m => m.Subject).FirstOrDefaultAsync(ct);
        if (last is null) return null;
        var subject = last.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? last : "Re: " + last;
        return subject.Length <= 200 ? subject : subject[..200];
    }

    private static async Task<IResult> MarkRead(Guid id, CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (conversation is null) return CrmResults.NotFound("Conversation");
        conversation.Unread = 0;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetStatus(Guid id, ConversationStatusBody req, CrmDb db, WorkspaceAccess access,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        if (!Enum.TryParse<ConversationStatus>(req.Status, true, out var status) || !Enum.IsDefined(status))
            return CrmResults.Invalid("status", "Use Open or Closed.");
        var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (conversation is null) return CrmResults.NotFound("Conversation");
        conversation.Status = status;
        if (status == ConversationStatus.Closed) conversation.Unread = 0;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Conversation", id.ToString(), $"{access.AuditTag} {status}");
        return Results.NoContent();
    }

    private static async Task<IResult> Assign(Guid id, ConversationAssignBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can assign conversations.");
        var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (conversation is null) return CrmResults.NotFound("Conversation");
        if (req.MemberId is { } mid && !await db.Members.AnyAsync(m => m.Id == mid && m.Active && m.Role != MemberRole.Viewer, ct))
            return CrmResults.Invalid("memberId", "Choose an active manager or seat in this workspace.");
        conversation.AssignedMemberId = req.MemberId;
        // A seat only sees contacts it owns or has a lead for, so the thread's contact comes with it.
        if (req.MemberId is { } owner && await db.Contacts.FirstOrDefaultAsync(c => c.Id == conversation.ContactId, ct) is { } contact)
            contact.OwnerMemberId = owner;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Assign", "Conversation", id.ToString(), $"{access.AuditTag} to {req.MemberId?.ToString() ?? "nobody"}");
        return Results.NoContent();
    }

    private static async Task<IResult> ForContact(Guid id, CrmDb db, CancellationToken ct)
    {
        if (!await db.Contacts.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Contact");
        var cid = await db.Conversations.Where(c => c.ContactId == id).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        return Results.Ok(new { conversationId = cid });
    }

    /// Opens (or finds) the conversation for a contact, so the team can write first.
    private static async Task<IResult> StartForContact(Guid id, CrmDb db, WorkspaceAccess access, InboxService inbox, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (contact is null) return CrmResults.NotFound("Contact");
        var conversation = await inbox.GetOrCreateConversationAsync(contact, ct);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { conversationId = conversation.Id });
    }

    // ---- channels ----

    private static async Task<IResult> Channels(CrmDb db, CancellationToken ct) =>
        Results.Ok(await db.InboxChannels.AsNoTracking().OrderBy(c => c.Channel).ThenBy(c => c.CreatedAt)
            .Select(c => new InboxChannelRow(c.Id, c.Channel.ToString(), c.Address, c.Label, c.Active, c.CreatedAt))
            .ToListAsync(ct));

    /// Sets the workspace's identity on one channel: the mailbox address, the Twilio number, the WhatsApp phone number
    /// id, the Telegram bot ("bot") or a new web chat key ("new"). An address can belong to one workspace only.
    private static async Task<IResult> SaveChannel(string channel, InboxChannelBody req, CrmDb db, WorkspaceAccess access,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the inbox channels.");
        if (!ChannelMap.TryParse(channel, out var ch)) return CrmResults.Invalid("channel", "Use Email, Sms, WhatsApp, Telegram or WebChat.");
        var existing = await db.InboxChannels.Where(c => c.Channel == ch).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        string? address = existing?.Address;
        if (req.Address is not null)
        {
            address = NormalizeAddress(ch, req.Address, access.DefaultCountry);
            if (address is null) return CrmResults.Invalid("address", AddressHint(ch));
        }
        if (address is null) return CrmResults.Invalid("address", AddressHint(ch));
        if (await db.InboxChannels.IgnoreQueryFilters()
                .AnyAsync(c => c.Channel == ch && c.Address == address && c.Id != (existing == null ? Guid.Empty : existing.Id), ct))
            return CrmResults.Conflict("That address is already used by a channel in another workspace (or this one).");
        var label = req.Label?.Trim();
        if (label is { Length: > 80 }) return CrmResults.Invalid("label", "Use up to 80 characters.");

        if (existing is null)
        {
            existing = new InboxChannel { Channel = ch, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.InboxChannels.Add(existing);
        }
        existing.Address = address;
        existing.Label = string.IsNullOrEmpty(label) ? (existing.Label.Length > 0 ? existing.Label : ChannelMap.Name(ch)) : label;
        existing.Active = req.Active ?? existing.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "InboxChannel", existing.Id.ToString(), $"{access.AuditTag} {ch} {(existing.Active ? "on" : "off")}");
        return Results.Ok(new InboxChannelRow(existing.Id, ch.ToString(), existing.Address, existing.Label, existing.Active, existing.CreatedAt));
    }

    internal static string? NormalizeAddress(MessageChannel ch, string raw, string defaultCountry)
    {
        var a = raw.Trim();
        switch (ch)
        {
            case MessageChannel.Email:
                return IntakeService.CleanEmail(a);
            case MessageChannel.Sms:
                return PhoneNumbers.Normalize(a, defaultCountry);
            case MessageChannel.WhatsApp:
                return a.Length is >= 5 and <= 20 && a.All(char.IsAsciiDigit) ? a : null;   // Meta's phone number id
            case MessageChannel.Telegram:
                return a.Equals("bot", StringComparison.OrdinalIgnoreCase) ? "bot" : null;     // one bot per deployment
            default:
                if (a.Equals("new", StringComparison.OrdinalIgnoreCase)) return NewWidgetKey();
                return a.StartsWith("wk_", StringComparison.Ordinal) && a.Length is >= 19 and <= 40
                    && a[3..].All(c => char.IsAsciiLetterOrDigit(c)) ? a : null;
        }
    }

    public static string NewWidgetKey() => "wk_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    private static string AddressHint(MessageChannel ch) => ch switch
    {
        MessageChannel.Email => "Give the mailbox's email address.",
        MessageChannel.Sms => "Give the Twilio number, e.g. +447700900999.",
        MessageChannel.WhatsApp => "Give the WhatsApp phone number id from Meta's API setup page (digits only).",
        MessageChannel.Telegram => "Use \"bot\": the one Telegram bot set in TELEGRAM_BOT_TOKEN.",
        _ => "Use \"new\" for a new widget key.",
    };

    // ---- demo ----

    /// Files a made-up inbound message exactly as a webhook would, for demos and testing without the providers.
    private static async Task<IResult> Simulate(SimulateBody req, CrmDb db, WorkspaceAccess access, InboxService inbox,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can simulate messages.");
        if (!ChannelMap.TryParse(req.Channel, out var ch) || ch == MessageChannel.WebChat)
            return CrmResults.Invalid("channel", "Use Email, Sms, WhatsApp or Telegram (web chat has its own demo page).");
        if (string.IsNullOrWhiteSpace(req.From)) return CrmResults.Invalid("from", "Say who it is from: an email, a phone number or a Telegram chat id.");
        if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Length > 4000) return CrmResults.Invalid("text", "Write the message, up to 4,000 characters.");
        var account = await db.InboxChannels.AsNoTracking().Where(c => c.Channel == ch).Select(c => c.Address).FirstOrDefaultAsync(ct);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var result = await inbox.ReceiveAsync(ws, new InboundMessage(ch.ToString(), account, req.From, req.Name, req.Subject, req.Text,
            $"sim-{Guid.NewGuid():N}", null, null), null, ct);
        await audit.WriteAsync("Simulate", "Conversation", result.ConversationId?.ToString() ?? "-", $"{access.AuditTag} {ch} {result.Outcome}");
        return Results.Ok(result);
    }

    internal static InboxMessageView ToView(InboxMessage m) => new(m.Id, m.Direction.ToString(), m.Channel.ToString(), m.Subject,
        m.Body, m.Status.ToString(), m.Detail, m.At, m.StatusAt, m.By,
        m.AiCategory?.ToString(), m.AiUrgency?.ToString(), m.AiMood?.ToString(), m.AiBy);

    private static string Who(ClaimsPrincipal user) => user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "system";
}
