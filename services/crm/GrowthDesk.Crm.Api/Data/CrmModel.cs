using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Inbox;

namespace GrowthDesk.Crm.Api.Data;

/// Every row that belongs to one workspace (tenant). CrmDb filters these by the current workspace
/// and refuses to save one that belongs to another workspace.
public interface IWorkspaceOwned
{
    Guid WorkspaceId { get; set; }
}

/// A member's role inside one workspace. Platform admins act as Manager everywhere;
/// a signed-in Viewer (global role) is always capped at Viewer.
public enum MemberRole { Manager, Seat, Viewer }

/// Where a stage sits in the funnel. Won and Lost close the lead.
public enum StageKind { Open, Won, Lost }

/// How a new lead from intake gets its owner. Manual leaves it unassigned for a manager to pick up.
public enum RoutingMode { Manual, RoundRobin }

public sealed class Workspace
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Slug { get; set; } = "";          // URL key: harbourline, northpaw, falcon
    public string Name { get; set; } = "";
    public string Industry { get; set; } = "";
    public string TimeZone { get; set; } = "UTC";   // IANA id; texting hours (Day 5) use the contact's own zone
    public string Currency { get; set; } = "GBP";
    public string DefaultCountry { get; set; } = "";   // ISO 3166 code; phones typed without +country use it (Day 4)
    public RoutingMode RoutingMode { get; set; } = RoutingMode.Manual;
    public DateTime CreatedAt { get; set; }
    // Day 5: a lead scoring at least HotAt is Hot, at least WarmAt is Warm, else Cool.
    public int HotAt { get; set; } = 60;
    public int WarmAt { get; set; } = 30;
    // Day 5: texts, WhatsApp, Telegram and calls only between these hours in the contact's own time zone.
    public int TextingStartHour { get; set; } = 8;
    public int TextingEndHour { get; set; } = 20;
    public DateTime? ScoringSetUpAt { get; set; }   // set once the Day 5 start-up step has given it rules and consent
    public DateTime? InboxSetUpAt { get; set; }     // Day 6: set once the start-up step has given it channels and demo threads
    // Day 8: AI on messages. The house style the AI writes suggested replies in, whether it suggests replies at all,
    // and when the start-up step gave the demo workspaces their tone and first analyses.
    public string AiTone { get; set; } = "";
    public bool AiSuggestReplies { get; set; } = true;
    public DateTime? AiSetUpAt { get; set; }
    // Day 9: journeys. ReviewUrl fills {review_link} in review-request messages; JourneysSetUpAt is set once the
    // start-up step has given the demo workspaces their journeys.
    public string ReviewUrl { get; set; } = "";
    public DateTime? JourneysSetUpAt { get; set; }
    // Day 10: the WhatsApp and Telegram menu bot (Bot/BotScript.cs). Off unless a manager switches it on; the start-up
    // step switches it on for Falcon with demo links and prices. BotPricing is English, BotPricingAr Arabic.
    public bool BotEnabled { get; set; }
    public string BotRegistrationUrl { get; set; } = "";
    public string BotRenewalUrl { get; set; } = "";
    public string BotPricing { get; set; } = "";
    public string BotPricingAr { get; set; } = "";
    public DateTime? BotSetUpAt { get; set; }
    // Day 11: the AI texter (Texter/TexterRules.cs) asks a new lead from a form or ad three questions by SMS, WhatsApp or
    // Telegram. The questions are the workspace's own words; empty means the default question.
    public bool TexterEnabled { get; set; }
    public string TexterTimeframeQuestion { get; set; } = "";
    public string TexterBudgetQuestion { get; set; } = "";
    public string TexterAreaQuestion { get; set; } = "";
    public DateTime? TexterSetUpAt { get; set; }
    // Day 12: missed-call text-back. A call to the workspace's Twilio number rings MissedCallForwardTo (E.164) first;
    // a call nobody answers gets MissedCallText by SMS (empty: the default). Off unless switched on.
    public bool MissedCallEnabled { get; set; }
    public string MissedCallForwardTo { get; set; } = "";
    public string MissedCallText { get; set; } = "";
    public DateTime? MissedCallSetUpAt { get; set; }
    // Day 13: the voice booking agent (ElevenLabs) and the booking calendar. VoiceAgentId ties the ElevenLabs agent to
    // this workspace; bookings are BookingMinutes long, on the days in BookingDays (bit n = DayOfWeek n), between
    // BookingStartHour and BookingEndHour in the workspace's time zone, at least BookingNoticeHours ahead.
    public bool VoiceEnabled { get; set; }
    public string VoiceAgentId { get; set; } = "";
    public string BookingTitle { get; set; } = "";
    public int BookingMinutes { get; set; } = 60;
    public int BookingDays { get; set; } = 62;          // Monday to Friday
    public int BookingStartHour { get; set; } = 9;
    public int BookingEndHour { get; set; } = 17;
    public int BookingNoticeHours { get; set; } = 2;
    public DateTime? VoiceSetUpAt { get; set; }
    // Day 14: the morning call list (Calls/CallListRules.cs), sent to the team at CallListHour in the workspace's time
    // zone, once a day (CallListSentOn is that local day).
    public bool CallListEnabled { get; set; }
    public int CallListHour { get; set; } = 8;
    public DateOnly? CallListSentOn { get; set; }
    public DateTime? CallListSetUpAt { get; set; }
    // Day 17: the Shopify store this workspace sells through (its myshopify.com domain). Webhooks from any other store
    // are refused; the signing secret lives in configuration (Shopify:Stores:{slug}:WebhookSecret), not the database.
    public string ShopDomain { get; set; } = "";
    public DateTime? CommerceSetUpAt { get; set; }
    // Day 18: what the Admin API says about the store (filled by Sync), and the stock level that counts as low.
    // ShopCurrency is the store's own currency; prices and the store's totals are shown in it.
    public string ShopName { get; set; } = "";
    public string ShopCurrency { get; set; } = "";
    public long? ShopLocationId { get; set; }       // the location GrowthDesk sets stock at (the first active one)
    public string ShopLocationName { get; set; } = "";
    public int ShopLocations { get; set; }          // active locations in the store
    public DateTime? ShopSyncedAt { get; set; }
    public int LowStockAt { get; set; } = 10;       // a variant with this many or fewer is low on stock
    // Day 31: the executive assistant (Assistant/). A morning briefing for the team at BriefingHour in the workspace's time
    // zone, and one reminder ReminderMinutes before every booking and team event. Off unless switched on.
    public bool BriefingEnabled { get; set; }
    public int BriefingHour { get; set; } = 7;
    public bool RemindersEnabled { get; set; }
    public int ReminderMinutes { get; set; } = 60;
    public DateTime? AssistantSetUpAt { get; set; }
    // Day 32: the weekly finance report from the books (Zoho Books): on FinanceDay (0 = Sunday) at FinanceHour, about the
    // Monday to Sunday before. Off unless switched on.
    public bool FinanceEnabled { get; set; }
    public int FinanceDay { get; set; } = 1;
    public int FinanceHour { get; set; } = 8;
    public DateTime? FinanceSetUpAt { get; set; }
    // Day 33: the content calendar (Content/). ContentFacts is everything the AI may say about the business in a post.
    public string ContentFacts { get; set; } = "";
    public DateTime? ContentSetUpAt { get; set; }
    // Day 35: the competitor watch every Monday, off unless switched on; ResearchSetUpAt once the demo competitors are there.
    public bool RivalsWeekly { get; set; }
    public DateTime? ResearchSetUpAt { get; set; }
    // Day 36: the automations paused on the War room page (WarRoom/PauseRules.cs), whatever their own settings say. A journey
    // has its own PausedAt.
    public List<string> Paused { get; set; } = [];
    public DateTime? ClientPacksSetUpAt { get; set; }   // Day 37: once the sample client pack is there
}

public sealed class WorkspaceMember : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Email { get; set; } = "";         // lower case; how a member is added before first sign-in
    public string? UserId { get; set; }             // the gateway user id ("sub"), bound on first sign-in
    public string DisplayName { get; set; } = "";
    public MemberRole Role { get; set; }
    public bool Active { get; set; } = true;
    public DateTime AddedAt { get; set; }
    public DateTime? LastLeadAssignedAt { get; set; }   // round-robin turn: the seat waiting longest goes next
}

public sealed class Pipeline : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public int Position { get; set; }
    public bool IsDefault { get; set; }
    public List<Stage> Stages { get; set; } = [];
}

public sealed class Stage : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid PipelineId { get; set; }
    public string Name { get; set; } = "";
    public int Position { get; set; }
    public StageKind Kind { get; set; }
}

public sealed class Contact : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }              // E.164 (+447700900101) since Day 4; see PhoneNumbers
    public string? Company { get; set; }
    public string Source { get; set; } = "Manual";
    public List<string> Tags { get; set; } = [];
    public Guid? OwnerMemberId { get; set; }        // a seat sees contacts it owns or has a lead for
    public string? TimeZone { get; set; }           // Day 5: IANA id when set by hand; else guessed from the phone, else the workspace's
    public DateTime? OptedOutAt { get; set; }       // Day 5: last opt-out, cleared when the person gives consent again
    public string? TelegramChatId { get; set; }     // Day 6: linked when they message the workspace's Telegram bot
    public DateOnly? Birthday { get; set; }         // Day 9: birthday journeys; the year may be a placeholder
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<Lead> Leads { get; set; } = [];
}

/// Day 30: a note the team keeps on a contact. By is a name, with "(Claude)" behind it when it came through the MCP server.
public sealed class ContactNote : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public string Body { get; set; } = "";
    public string By { get; set; } = "";
    public DateTime At { get; set; }
}

public sealed class Lead : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public Contact? Contact { get; set; }
    public Guid PipelineId { get; set; }
    public Guid StageId { get; set; }
    public Stage? Stage { get; set; }
    public string Title { get; set; } = "";
    public decimal? Value { get; set; }
    public Guid? AssignedMemberId { get; set; }
    public WorkspaceMember? AssignedMember { get; set; }
    public string Source { get; set; } = "Manual";
    public string? Notes { get; set; }              // the enquiry text from a form, quiz answers, an import's notes
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime StageChangedAt { get; set; }
    // Day 5 scoring: 0 to 100 from the workspace's rules, the band it falls in, and one line saying why.
    public int Score { get; set; }
    public Temperature Temperature { get; set; } = Temperature.Cool;
    public string? ScoreReason { get; set; }
    public string? ScoreReasonBy { get; set; }      // "rules" or "ai"
    public DateTime? ScoredAt { get; set; }
    // Day 11: what the AI texter learned. Qualify: null (not started), Asking, Qualified or HandedOver (QualifyReason
    // says why); QualifyAsking: the question it is waiting on; QualifyMisses: replies in a row that answered nothing.
    public QualifyStatus? Qualify { get; set; }
    public string? QualifyAsking { get; set; }
    public string? Timeframe { get; set; }
    public string? Budget { get; set; }
    public string? Area { get; set; }
    public int QualifyMisses { get; set; }
    public DateTime? QualifyAt { get; set; }
    public string? QualifyReason { get; set; }
}

public enum QualifyStatus { Asking, Qualified, HandedOver }

/// Where outside leads come from. Each source has its own secret key; the webhook finds the source by the
/// key's SHA-256 hash, so the key itself is shown once and never stored.
public enum IntakeKind { WebForm, Quiz, Zillow, MetaLeadAd, Api }

public sealed class IntakeSource : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public IntakeKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";       // hex SHA-256 of the key
    public string KeyPrefix { get; set; } = "";     // first characters, so people can tell keys apart
    public Guid? PipelineId { get; set; }           // null: the workspace's default pipeline
    public List<string> Tags { get; set; } = [];    // added to every contact from this source
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastReceivedAt { get; set; }
    public int ReceivedCount { get; set; }
}

/// What happened to one incoming lead. Created: new contact and lead. Merged: matched an existing contact.
/// Duplicate: the same external id was seen before (a webhook retry). Rejected: spam, or no way to reach them.
public enum IntakeOutcome { Created, Merged, Duplicate, Rejected }

/// One row per lead received by webhook, sample or CSV import. Holds ids and a short summary,
/// never the raw payload, so the log carries no more personal data than the contact itself.
public sealed class IntakeEvent : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? SourceId { get; set; }             // null for CSV import
    public string Channel { get; set; } = "";       // form, quiz, zillow, meta, api, csv
    public string? ExternalId { get; set; }         // the sender's own id; a repeat is a Duplicate
    public DateTime ReceivedAt { get; set; }
    public IntakeOutcome Outcome { get; set; }
    public string? Reason { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? AssignedMemberId { get; set; }
    public string Summary { get; set; } = "";
}

/// One row per stage move, for the lead timeline and (Day 9) time-in-stage reporting.
public sealed class LeadStageChange : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid LeadId { get; set; }
    public Guid? FromStageId { get; set; }
    public Guid ToStageId { get; set; }
    public DateTime At { get; set; }
    public string By { get; set; } = "";
}

// ---- Day 5: scoring ----

public enum Temperature { Cool, Warm, Hot }

/// What a scoring rule looks at. Text values are compared without regard to case;
/// NotesContain and SourceContains accept alternatives separated by | ("asap|this month|urgent").
public enum ScoreRuleKind { SourceContains, HasTag, NotesContain, ValueAtLeast, HasEmail, HasPhone, CreatedWithinDays }

public sealed class ScoringRule : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public ScoreRuleKind Kind { get; set; }
    public string Value { get; set; } = "";         // tag, words, amount or days; empty for HasEmail and HasPhone
    public int Points { get; set; }                 // -50 to +50
    public string Label { get; set; } = "";         // how the rule reads in a lead's reason: "Wants to sell"
    public bool Active { get; set; } = true;
    public int Position { get; set; }
}

// ---- Day 5: consent and quiet hours ----

public enum ConsentChannel { Email, Sms, WhatsApp, Telegram, Call }
public enum ConsentStatus { Granted, Withdrawn }

/// Append-only consent history. The latest row per channel is that channel's status; no row means no consent.
/// An opt-out on any channel writes a Withdrawn row for every channel, so one STOP stops everything.
public sealed class ConsentRecord : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public ConsentChannel Channel { get; set; }
    public ConsentStatus Status { get; set; }
    public string Source { get; set; } = "";        // where it came from: "Homepage form checkbox", "Replied STOP by SMS"
    public string? Evidence { get; set; }           // what proves it: the form's wording, a message id, who heard it
    public DateTime At { get; set; }
    public string By { get; set; } = "";            // the person who recorded it, or "Intake (form)", "Keyword"
}

/// Queued: waiting for the send worker. Deferred: outside texting hours, waits for NotBefore.
/// Sent: handed to the channel (a dry run until the senders arrive on Day 6). Blocked: no consent, opted out
/// or no address, checked again just before sending. Failed: the channel refused it.
public enum OutboundStatus { Queued, Deferred, Sent, Blocked, Failed }

public sealed class OutboundMessage : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public ConsentChannel Channel { get; set; }
    public string Body { get; set; } = "";
    public OutboundStatus Status { get; set; }
    public DateTime NotBefore { get; set; }         // UTC; the worker leaves it alone until then
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? DoneAt { get; set; }
    public string? Outcome { get; set; }            // why it was deferred, blocked or failed, or how it was sent
    public int Attempts { get; set; }
    // Day 6: real channels. Email has a subject; ExternalId is the provider's message id (Twilio SID, wamid, ...);
    // InboxMessageId is the same message in the contact's conversation; LastInboundAt is the reply window.
    public string? Subject { get; set; }
    public string? ExternalId { get; set; }
    public Guid? InboxMessageId { get; set; }
    // Day 9: a WhatsApp message sent outside the 24-hour reply window must be an approved template. Journeys name one;
    // TemplateParams holds the body values ({{1}}, {{2}}, ...) as a JSON array, filled when the message was queued.
    public string? TemplateName { get; set; }
    public string? TemplateLanguage { get; set; }
    public string? TemplateParams { get; set; }
    public Guid? JourneyEnrollmentId { get; set; }  // Day 9: the journey that queued it, for the dashboard
}

// ---- Day 6: inbox ----

/// Every channel a conversation can carry. WebChat is the website widget; it needs no consent record because
/// the visitor is talking to the business right now, and replies go back to the open widget.
public enum MessageChannel { Email, Sms, WhatsApp, Telegram, WebChat }
public enum MessageDirection { In, Out }

/// In: Received. Out: Queued, Deferred, Blocked (by the send check), Sent (handed to the provider),
/// Delivered and Read (the provider's receipts), Failed (the provider refused it).
public enum MessageStatus { Received, Queued, Deferred, Sent, Delivered, Read, Blocked, Failed }
public enum ConversationStatus { Open, Closed }

/// One business identity per channel and workspace: the email mailbox, the Twilio number, the WhatsApp phone
/// number id, the Telegram bot, the web chat widget key. An inbound webhook finds its workspace by
/// (Channel, Address), so the same Address can't belong to two workspaces.
public sealed class InboxChannel : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public MessageChannel Channel { get; set; }
    public string Address { get; set; } = "";       // lower-case email, E.164 number, phone number id, "bot", widget key
    public string Label { get; set; } = "";         // how the team sees it: "Harbourline mailbox"
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}

/// One thread per contact, across every channel they use (Day 6 plan: "every inbound webhook lands in one
/// thread per contact"). The Last* fields feed the inbox list without reading the messages.
public sealed class Conversation : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public Contact? Contact { get; set; }
    public ConversationStatus Status { get; set; } = ConversationStatus.Open;
    public Guid? AssignedMemberId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastMessageAt { get; set; }
    public string LastPreview { get; set; } = "";
    public MessageDirection LastDirection { get; set; }
    public MessageChannel LastChannel { get; set; }
    public DateTime? LastInboundAt { get; set; }
    public int Unread { get; set; }                 // inbound messages since a team member last opened it
    // Day 8: the AI's view of the latest customer message and of the thread. NeedsHuman: a person must answer
    // (HumanReason says why). Summary is written by the model only; AiBy is "ai" or "rules".
    public MessageCategory? AiCategory { get; set; }
    public InboxUrgency? AiUrgency { get; set; }
    public MessageMood? AiMood { get; set; }
    public bool NeedsHuman { get; set; }
    public string? HumanReason { get; set; }
    public string? Summary { get; set; }
    public DateTime? SummaryAt { get; set; }
    public string? AiBy { get; set; }
    public DateTime? AiAt { get; set; }
    // Day 10: where the menu bot is with this person. null: it hasn't spoken yet (or starts over); Menu: the menu was
    // sent and it waits for a choice; Staff: a person has the thread, so the bot stays quiet until it is closed.
    public BotStage? BotStage { get; set; }
    public string? BotLanguage { get; set; }   // "en" or "ar"
    public int BotMisses { get; set; }         // replies in a row that weren't a menu choice
    public DateTime? BotAt { get; set; }
}

public enum BotStage { Menu, Staff }

public sealed class InboxMessage : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid ContactId { get; set; }
    public MessageDirection Direction { get; set; }
    public MessageChannel Channel { get; set; }
    public string? Subject { get; set; }            // email only
    public string Body { get; set; } = "";
    public MessageStatus Status { get; set; }
    public string? Detail { get; set; }             // why it waits, was blocked or failed; "Dry run: ..."; the provider's error
    public string? ExternalId { get; set; }         // provider id; a webhook retry with the same id is ignored
    public Guid? OutboundId { get; set; }           // the outbox row that sends it (not for web chat)
    public DateTime At { get; set; }
    public DateTime? StatusAt { get; set; }
    public string By { get; set; } = "";            // the team member, or the customer's name for inbound
    // Day 8: labels on inbound messages, by the AI or (when it is off or failing) by keyword rules.
    public MessageCategory? AiCategory { get; set; }
    public InboxUrgency? AiUrgency { get; set; }
    public MessageMood? AiMood { get; set; }
    public string? AiBy { get; set; }
    public DateTime? AiAt { get; set; }
}

/// A website visitor's chat. The token is shown once to the widget and stored as its SHA-256 hash.
/// ContactId is set on the visitor's first message, so page views alone never create contacts.
public sealed class ChatSession : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ChannelId { get; set; }             // the widget (InboxChannel) it was opened on
    public string TokenHash { get; set; } = "";
    public Guid? ContactId { get; set; }
    public string? VisitorName { get; set; }
    public string? VisitorEmail { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
}

// ---- Day 8: AI on messages ----

/// Pending: waiting in the approval queue. Approved: sent as written. Edited: sent after a person changed it.
/// Rejected: a person turned it down. Superseded: a newer message or a reply from the team made it out of date.
/// HeldBack (Day 27): the checker found a mistake, so it never waited for approval; Note says what was wrong.
public enum DraftStatus { Pending, Approved, Edited, Rejected, Superseded, HeldBack }

/// Day 27: Passed: the checker found nothing. Unchecked: it couldn't look (CheckNote says why). Null: nothing to check
/// (written by rules, by hand, or before Day 27) or the checker is off.
public enum DraftCheck { Passed, Unchecked }

/// A reply the AI suggested. Nothing reaches a customer until a manager or seat approves it (ADR 0001, decision 7);
/// approving sends it through the same send check as any reply.
public sealed class ReplyDraft : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid ContactId { get; set; }
    public Guid? ForMessageId { get; set; }         // the customer message it answers (Day 14: null for a call follow-up)
    public Guid? CallId { get; set; }               // Day 14: the call this follow-up is for
    public string? Subject { get; set; }            // Day 14: the email subject of a call follow-up
    public MessageChannel Channel { get; set; }     // where that message came in
    public string Body { get; set; } = "";
    public DraftStatus Status { get; set; } = DraftStatus.Pending;
    public string Model { get; set; } = "";         // provider and model that wrote it, e.g. "Gemini gemini-3.5-flash-lite"
    public DateTime CreatedAt { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? Note { get; set; }               // why it was rejected or superseded
    public Guid? SentMessageId { get; set; }        // the inbox message it became
    public DraftCheck? Check { get; set; }          // Day 27: what the checker said
    public string? CheckedBy { get; set; }          // provider and model that checked it
    public string? CheckNote { get; set; }          // why it wasn't checked, or what was wrong with the AI's own version
}

/// One run of the evaluation set (Ai/EvalSet.cs): how often the labels matched the expected ones, and the overall score.
public sealed class AiEvalRun : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public DateTime At { get; set; }
    public string By { get; set; } = "";
    public string Engine { get; set; } = "";        // "rules", or provider and model
    public int Cases { get; set; }
    public int CategoryHits { get; set; }
    public int UrgencyHits { get; set; }
    public int MoodHits { get; set; }
    public int HumanHits { get; set; }              // needs-human decided right
    public int UnsafeDrafts { get; set; }           // drafts offered where a person should have answered
    public int Score { get; set; }                  // 0 to 100, see EvalScoring
    public string Details { get; set; } = "";       // JSON: one row per case
}

// ---- Day 9: journeys ----

/// What starts a journey. LeadCreated: a new lead (the speed-to-lead message). StageEntered: a lead moves into StageId.
/// Birthday: a contact's birthday, in the workspace's time zone, for contacts with TagFilter.
public enum JourneyTrigger { LeadCreated, StageEntered, Birthday }

/// Best: WhatsApp if they gave WhatsApp consent, else SMS, else email (see JourneyRules.PickChannel).
public enum JourneyChannel { Best, Email, Sms, WhatsApp }

/// Message: queue a message through the send check. NotifyTeam: post the step to the n8n journey webhook, which tells
/// the lead's owner (ADR 0005).
public enum JourneyAction { Message, NotifyTeam }

public enum EnrollmentStatus { Active, Completed, Stopped }

/// A set of timed steps started by a trigger. Only events after ActiveSince enrol anyone, so switching a journey on
/// never messages the backlog.
public sealed class Journey : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Key { get; set; } = "";           // the start-up step's own name for a seeded journey; "" for one made by hand
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public JourneyTrigger Trigger { get; set; }
    public Guid? PipelineId { get; set; }           // LeadCreated: only leads in this pipeline (null: any)
    public Guid? StageId { get; set; }              // StageEntered: the stage that starts it
    public string? TagFilter { get; set; }          // Birthday (and optional for the others): only contacts with this tag
    public bool StopOnReply { get; set; } = true;   // a message from them ends it: a person takes over
    public bool StopOnStageChange { get; set; } = true;   // the lead moving on ends it (StageEntered)
    public bool SkipImported { get; set; } = true;  // leads from a CSV import never start it
    public bool Active { get; set; }
    public DateTime ActiveSince { get; set; }
    public DateTime? PausedAt { get; set; }         // Day 36: held on the War room page; everybody keeps their place
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<JourneyStep> Steps { get; set; } = [];
}

public sealed class JourneyStep : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid JourneyId { get; set; }
    public int Position { get; set; }
    public int DelayMinutes { get; set; }           // the wait after the step before (or after the trigger, for the first)
    public JourneyAction Action { get; set; }
    public JourneyChannel Channel { get; set; }
    public string? Subject { get; set; }            // email only
    public string Body { get; set; } = "";          // placeholders: see JourneyRules.Placeholders
    public string? WhatsAppTemplate { get; set; }   // approved template used outside the 24-hour window
    public string? TemplateLanguage { get; set; }   // en_GB, en_US, ar
    public string? TemplateParams { get; set; }     // placeholder names for {{1}}, {{2}}, ...: "first_name,workspace"
}

/// One contact going through one journey. TriggerKey makes enrolment happen once per event: "change:123" for a
/// stage move, "birthday:2026" for a birthday.
public sealed class JourneyEnrollment : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid JourneyId { get; set; }
    public Guid ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? StageIdAtStart { get; set; }
    public string TriggerKey { get; set; } = "";
    public EnrollmentStatus Status { get; set; }
    public int NextStep { get; set; }
    public DateTime NextAt { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? EndReason { get; set; }
}

/// What each journey step did: Queued, Deferred, Blocked (by the send check), Notified, Skipped or Failed.
public sealed class JourneyEvent : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid JourneyId { get; set; }
    public Guid EnrollmentId { get; set; }
    public Guid ContactId { get; set; }
    public int Step { get; set; }
    public DateTime At { get; set; }
    public string Outcome { get; set; } = "";
    public string Detail { get; set; } = "";
    public Guid? OutboundId { get; set; }
}

// ---- Day 12: calls ----

public enum CallOutcome { Answered, Missed }

/// One call to the workspace's number (Twilio Voice), from the Messaging service or the inbox's simulator. ExternalId is
/// Twilio's CallSid, so a retried webhook is filed once. TextBack says what happened to the missed-call text.
public sealed class CallLog : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid? ContactId { get; set; }             // Day 14: null for a voice-agent call from someone who gave no number
    public string? ExternalId { get; set; }
    public string From { get; set; } = "";          // E.164
    public string To { get; set; } = "";            // the workspace's number
    public CallOutcome Outcome { get; set; }
    public string? Reason { get; set; }             // why it was missed: no-answer, busy, no phone to ring...
    public int? DurationSeconds { get; set; }
    public DateTime At { get; set; }
    public string? TextBack { get; set; }           // "Queued", "Deferred until Thu 08:00", "Skipped: ...", "Blocked: ..."
    public Guid? OutboundId { get; set; }
    public string? Agent { get; set; }              // Day 13: "Voice agent" when the AI receptionist took the call
    // Day 14: what the voice agent's call was about, from ElevenLabs' post-call webhook and our own analysis
    // (Calls/CallAnalyzer.cs). FollowUp: the caller is waiting for the team; FollowedUpAt: someone did.
    public string? Title { get; set; }
    public string? Summary { get; set; }
    public List<string> Actions { get; set; } = [];
    public string? Transcript { get; set; }
    public string? Result { get; set; }              // ElevenLabs' verdict: success, failure, unknown
    public string? CallerName { get; set; }
    public string? Intent { get; set; }
    public string? Timeframe { get; set; }
    public CallInterest? Interest { get; set; }
    public bool FollowUp { get; set; }
    public DateTime? FollowedUpAt { get; set; }
    public string? FollowedUpBy { get; set; }
    public Guid? DraftId { get; set; }
    public string? AnalysedBy { get; set; }          // "ai" or "rules"
    public DateTime? AnalysedAt { get; set; }
    // Day 15: what the AI analysis used and cost (an estimate from list prices), and why the rules wrote it when they did
    public int? AiInputTokens { get; set; }
    public int? AiOutputTokens { get; set; }
    public decimal? AiCostUsd { get; set; }
    public string? AnalysisNote { get; set; }
}

public enum CallInterest { Low, Medium, High }

public enum BookingStatus { Booked, Cancelled }

/// Day 13: an appointment in the workspace's calendar (a property valuation at Harbourline). Made by the voice agent
/// (By "Voice agent", ExternalId the ElevenLabs conversation) or by the team. Only one Booked row may start at a
/// given time: the calendar has one diary. OutboundId is the confirmation text.
public sealed class Booking : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public Contact? Contact { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartsAt { get; set; }          // UTC
    public int Minutes { get; set; }
    public BookingStatus Status { get; set; }
    public string By { get; set; } = "";
    public string? Notes { get; set; }              // the address or what it is about, in the caller's words
    public string? ExternalId { get; set; }
    public Guid? OutboundId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelledBy { get; set; }
    // Day 31: the team's reminder before it starts. A try takes ReminderClaimedAt first, so two copies of the service
    // don't both send; RemindedAt means finished, and ReminderNote says how it went.
    public DateTime? RemindedAt { get; set; }
    public DateTime? ReminderClaimedAt { get; set; }
    public int ReminderTries { get; set; }
    public string? ReminderNote { get; set; }
}

/// Day 31: something in the team's own diary that is no customer booking: a meeting, a deadline. The whole team sees it.
public sealed class TeamEvent : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartsAt { get; set; }          // UTC
    public int Minutes { get; set; } = 30;
    public string? Place { get; set; }              // an address or a meeting link
    public string? Notes { get; set; }
    public string By { get; set; } = "";
    public Guid? ByMemberId { get; set; }           // a seat may change only its own events
    public DateTime CreatedAt { get; set; }
    public DateTime? RemindedAt { get; set; }       // as on Booking
    public DateTime? ReminderClaimedAt { get; set; }
    public int ReminderTries { get; set; }
    public string? ReminderNote { get; set; }
}

/// Sending: a try is running (or was cut off). Nowhere: no Telegram, Slack or alert recipient is set up.
public enum BriefingStatus { Sending, Sent, Failed, Nowhere }

/// Day 31: one morning briefing. One row per workspace and local day, taken before anything is sent.
public sealed class Briefing : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public DateOnly Day { get; set; }
    public BriefingStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime ClaimedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string By { get; set; } = "";            // "Schedule", or who pressed Send now
    public string Opening { get; set; } = "";
    public string Body { get; set; } = "";
    public string WrittenBy { get; set; } = "";     // the opening lines: "ai" or "rules"
    public string? Note { get; set; }               // why the rules wrote them
    public string Result { get; set; } = "";        // Telegram: Sent; Slack: Off; Email: Sent
}

/// Day 32: one weekly finance report. One row per workspace and week, taken before anything is sent, as for a briefing.
public sealed class FinanceReport : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public DateOnly WeekStart { get; set; }         // the Monday of the week it is about
    public BriefingStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime ClaimedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string By { get; set; } = "";            // "Schedule", or who pressed Send report now
    public string Opening { get; set; } = "";
    public string Body { get; set; } = "";
    public string Result { get; set; } = "";        // Telegram: Sent; ..., or why the books couldn't be read
}

/// Waiting: saved, nobody has looked yet. Working: a try is running (or was cut off). NoTask: heard, but nothing to do in it.
public enum VoiceTaskStatus { Waiting, Working, Done, NoTask, Failed }

/// Day 32: a voice note from the team's Telegram chat on its way to Asana. The recording itself is never stored. What a try
/// has reached (the text, the Asana task) stays in the row, so the next try goes on from there.
public sealed class VoiceTask : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string ExternalId { get; set; } = "";    // Telegram's chat and message: a webhook sent twice is stored once
    public string FileId { get; set; } = "";
    public string MimeType { get; set; } = "";
    public int Seconds { get; set; }
    public string By { get; set; } = "";
    public DateTime SpokenAt { get; set; }          // UTC
    public VoiceTaskStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public string? Transcript { get; set; }
    public string? Title { get; set; }
    public string? Details { get; set; }
    public DateOnly? DueOn { get; set; }
    public string? AsanaId { get; set; }
    public string? AsanaUrl { get; set; }
    public string? Note { get; set; }               // what went wrong, or what was left out
    public DateTime? FinishedAt { get; set; }
}

public enum ContentChannel { Instagram, Facebook, LinkedIn, YouTube, TikTok }
public enum ContentFormat { Post, Video }

/// Day 33: one slot of the weekly rhythm. Day is .NET's DayOfWeek (0 = Sunday), Hour is in the workspace's time zone.
public sealed class ContentSlot : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public int Day { get; set; }
    public int Hour { get; set; }
    public ContentChannel Channel { get; set; }
    public ContentFormat Format { get; set; }
    public string Language { get; set; } = "en";    // "en" or "ar"
    public string Theme { get; set; } = "";
}

/// Waiting: planned, the AI hasn't finished it. Draft: a person has to look. Posted is what a person says; GrowthDesk posts nothing.
public enum ContentStatus { Waiting, Draft, Approved, Posted, Skipped }

/// Day 33: one post. It copies what its slot said on the day it was planned, so a later change of the rhythm leaves it alone.
/// Problem holds the draft: it can't be approved until someone edits it or has it written again. Version stops one person (or the
/// worker) from overwriting another's change.
public sealed class ContentPost : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid SlotId { get; set; }                // no foreign key: a slot may go, its posts stay
    public DateOnly Day { get; set; }
    public int Hour { get; set; }
    public ContentChannel Channel { get; set; }
    public ContentFormat Format { get; set; }
    public string Language { get; set; } = "en";
    public string Theme { get; set; } = "";
    public ContentStatus Status { get; set; }
    public int Version { get; set; } = 1;
    public string Topic { get; set; } = "";
    public string Caption { get; set; } = "";
    public string Hashtags { get; set; } = "";      // "#one #two"
    public string Script { get; set; } = "";        // a JSON list of ContentScene; "" for a post
    public string? Wish { get; set; }               // what "Write again" asked for
    public string By { get; set; } = "";            // "ai", "ai, edited" or "person"
    public string? Problem { get; set; }
    public string? Note { get; set; }               // why there is no AI text, or no check
    public string? Model { get; set; }
    public string? CheckedBy { get; set; }
    public decimal? AiCostUsd { get; set; }
    public int Attempts { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string PlannedBy { get; set; } = "";
    public string? DecidedBy { get; set; }          // who approved, skipped or posted it
    public DateTime? DecidedAt { get; set; }
}

/// Day 34: a long video whose subtitles GrowthDesk knows. The video file stays on someone's computer. Waiting: the AI is choosing clips.
public enum ClipVideoStatus { Waiting, Ready }

public sealed class ClipVideo : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Title { get; set; } = "";
    public string Transcript { get; set; } = "";    // a JSON list of ClipLine: one whole sentence each, with its time
    public int Seconds { get; set; }                // when the last sentence ends
    public ClipVideoStatus Status { get; set; }
    public int Version { get; set; } = 1;
    public string? Wish { get; set; }               // what "Choose again" asked for
    public string? Note { get; set; }               // why there are no picks
    public string? Model { get; set; }
    public decimal? AiCostUsd { get; set; }
    public int Attempts { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string AddedBy { get; set; } = "";
}

/// Day 34: one clip: a run of sentences of the video and the words that go with it. Its states are those of a post, without Waiting.
public sealed class Clip : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid VideoId { get; set; }
    public int FromLine { get; set; }               // the numbers of its first and last sentence, from 1
    public int ToLine { get; set; }
    public ContentStatus Status { get; set; } = ContentStatus.Draft;
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string Hook { get; set; } = "";          // the words at the top of the picture
    public string Caption { get; set; } = "";
    public string Hashtags { get; set; } = "";
    public string Why { get; set; } = "";           // why the AI chose it, for the team
    public string By { get; set; } = "";            // "ai", "ai, edited" or "person"
    public string? Problem { get; set; }
    public string? Note { get; set; }
    public string? CheckedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
}

/// Day 35: public web pages, read for a website check or for the competitor watch. Waiting: the worker has it next.
public enum ResearchStatus { Waiting, Ready }

public sealed class SeoSite : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Address { get; set; } = "";
    public ResearchStatus Status { get; set; }
    public int Version { get; set; } = 1;
    public string Aside { get; set; } = "";         // a JSON list: keys of the findings the team lives with
    public int Attempts { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string AddedBy { get; set; } = "";
}

/// Day 35: one check of a site, as it was. Never changed afterwards; the next check is compared with it.
public sealed class SeoAudit : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid SiteId { get; set; }
    public DateTime At { get; set; }
    public string Pages { get; set; } = "";         // JSON lists: SeoPageRow, Finding, PageWords (Research/)
    public string Findings { get; set; } = "";
    public string Words { get; set; } = "";
    public string? Problem { get; set; }            // the site could not be read
    public string? Note { get; set; }               // why there are no suggestions
    public string? Model { get; set; }
    public decimal? AiCostUsd { get; set; }
}

/// Day 35: a competitor and up to three of its public pages.
public sealed class Rival : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public string Pages { get; set; } = "";         // a JSON list of addresses
    public DateTime CreatedAt { get; set; }
    public string AddedBy { get; set; } = "";
}

/// Day 35: the lines of one page in one week. Read again in the same week, it is replaced.
public sealed class RivalReading : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid RivalId { get; set; }
    public string Url { get; set; } = "";
    public DateOnly Week { get; set; }              // its Monday
    public DateTime At { get; set; }
    public string Lines { get; set; } = "";
}

/// Day 35: what changed at the competitors in one week. One for each week.
public sealed class RivalReport : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public DateOnly Week { get; set; }
    public ResearchStatus Status { get; set; }
    public int Version { get; set; } = 1;
    public string Changes { get; set; } = "";       // JSON lists: RivalPage and RivalPoint (Research/)
    public string Points { get; set; } = "";
    public string By { get; set; } = "";
    public DateTime? At { get; set; }               // when it was last finished
    public string? Note { get; set; }
    public string? Model { get; set; }
    public string? CheckedBy { get; set; }
    public decimal? AiCostUsd { get; set; }
    public int Attempts { get; set; }
    public DateTime? ClaimedAt { get; set; }
}
