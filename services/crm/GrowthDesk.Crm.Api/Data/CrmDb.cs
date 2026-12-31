using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.ClientPacks;
using GrowthDesk.Crm.Api.WarRoom;
using GrowthDesk.Crm.Api.Payments;
using GrowthDesk.Shared.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Data;

/// CRM data. Row-level tenancy (ADR 0001, decision 4): every workspace-owned table carries WorkspaceId,
/// a query filter limits reads to the current workspace (and a seat to its own leads and contacts),
/// and SaveChanges refuses writes that cross workspaces.
public sealed class CrmDb(DbContextOptions<CrmDb> options, WorkspaceAccess access) : DbContext(options)
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceMember> Members => Set<WorkspaceMember>();
    public DbSet<Pipeline> Pipelines => Set<Pipeline>();
    public DbSet<Stage> Stages => Set<Stage>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<LeadStageChange> StageChanges => Set<LeadStageChange>();
    public DbSet<IntakeSource> IntakeSources => Set<IntakeSource>();
    public DbSet<IntakeEvent> IntakeEvents => Set<IntakeEvent>();
    public DbSet<ScoringRule> ScoringRules => Set<ScoringRule>();
    public DbSet<ConsentRecord> Consents => Set<ConsentRecord>();
    public DbSet<OutboundMessage> Outbound => Set<OutboundMessage>();
    public DbSet<InboxChannel> InboxChannels => Set<InboxChannel>();
    public DbSet<ContactNote> ContactNotes => Set<ContactNote>();   // Day 30
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<ChatSession> ChatSessions => Set<ChatSession>();
    public DbSet<ReplyDraft> ReplyDrafts => Set<ReplyDraft>();
    public DbSet<AiEvalRun> AiEvalRuns => Set<AiEvalRun>();
    public DbSet<Journey> Journeys => Set<Journey>();
    public DbSet<JourneyStep> JourneySteps => Set<JourneyStep>();
    public DbSet<JourneyEnrollment> JourneyEnrollments => Set<JourneyEnrollment>();
    public DbSet<JourneyEvent> JourneyEvents => Set<JourneyEvent>();
    public DbSet<CallLog> Calls => Set<CallLog>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<TeamEvent> TeamEvents => Set<TeamEvent>();   // Day 31: the team's own diary
    public DbSet<Briefing> Briefings => Set<Briefing>();      // Day 31: morning briefings
    public DbSet<FinanceReport> FinanceReports => Set<FinanceReport>();   // Day 32: weekly finance reports
    public DbSet<VoiceTask> VoiceTasks => Set<VoiceTask>();   // Day 32: voice notes on their way to Asana
    public DbSet<ContentSlot> ContentSlots => Set<ContentSlot>();   // Day 33: the content calendar's weekly rhythm
    public DbSet<ContentPost> ContentPosts => Set<ContentPost>();   // Day 33: planned posts, their captions and scripts
    public DbSet<ClipVideo> ClipVideos => Set<ClipVideo>();   // Day 34: long videos, by their subtitles
    public DbSet<Clip> Clips => Set<Clip>();                  // Day 34: the short clips chosen from them
    public DbSet<SeoSite> SeoSites => Set<SeoSite>();         // Day 35: websites and their checks
    public DbSet<SeoAudit> SeoAudits => Set<SeoAudit>();
    public DbSet<Rival> Rivals => Set<Rival>();               // Day 35: competitors, their pages week by week, the weekly summary
    public DbSet<RivalReading> RivalReadings => Set<RivalReading>();
    public DbSet<RivalReport> RivalReports => Set<RivalReport>();
    public DbSet<AutomationPause> Pauses => Set<AutomationPause>();       // Day 36: the war room
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<IncidentNote> IncidentNotes => Set<IncidentNote>();
    public DbSet<IncidentFailure> IncidentFailures => Set<IncidentFailure>();
    public DbSet<ClientPack> ClientPacks => Set<ClientPack>();            // Day 37: the consultant's client packs
    public DbSet<ClientPackTick> ClientPackTicks => Set<ClientPackTick>();
    public DbSet<CommerceEvent> CommerceEvents => Set<CommerceEvent>();   // Day 17: the Shopify webhook pipeline
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<ShopOrder> Orders => Set<ShopOrder>();
    public DbSet<ShopOrderLine> OrderLines => Set<ShopOrderLine>();
    public DbSet<Lot> Lots => Set<Lot>();                          // Day 19: supplier lots, the trace and the recall
    public DbSet<LotAllocation> LotAllocations => Set<LotAllocation>();
    public DbSet<RecallNotice> RecallNotices => Set<RecallNotice>();
    public DbSet<SalesRep> SalesReps => Set<SalesRep>();                      // Day 20: reps, commissions, wholesale
    public DbSet<Commission> Commissions => Set<Commission>();
    public DbSet<WholesaleAccount> WholesaleAccounts => Set<WholesaleAccount>();
    public DbSet<DiscountSuggestion> DiscountSuggestions => Set<DiscountSuggestion>();   // Day 21: AI discount suggestions
    public DbSet<AccessOffer> AccessOffers => Set<AccessOffer>();   // Day 22: what a payment gives access to
    public DbSet<PaymentRecord> Payments => Set<PaymentRecord>();   // Day 22: Razorpay payment links and what became of them
    public DbSet<AccessGrant> AccessGrants => Set<AccessGrant>();   // Day 22: access a payment gave, revoked on a full refund

    // Read by the query filters at query time (EF parameterises DbContext properties).
    public Guid CurrentWorkspaceId => access.WorkspaceId;
    public Guid? CurrentSeatMemberId => access.SeatMemberId;

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("crm");
        b.AddOpsTables();

        b.Entity<Workspace>(e =>
        {
            e.ToTable("workspaces");
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Slug).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Industry).HasMaxLength(200);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.DefaultCountry).HasMaxLength(2).HasDefaultValue("");
            e.Property(x => x.RoutingMode).HasConversion<string>().HasMaxLength(20).HasDefaultValue(RoutingMode.Manual);
            // Day 5: defaults in the database too, so the migration fills the existing workspaces
            e.Property(x => x.HotAt).HasDefaultValue(60);
            e.Property(x => x.WarmAt).HasDefaultValue(30);
            e.Property(x => x.TextingStartHour).HasDefaultValue(8);
            e.Property(x => x.TextingEndHour).HasDefaultValue(20);
            // Day 8: AiSuggestReplies has no database default on purpose (EF would treat false as "unset");
            // the Day 8 start-up step switches it on for the workspaces that existed before.
            e.Property(x => x.AiTone).HasMaxLength(500);
            e.Property(x => x.ReviewUrl).HasMaxLength(300).HasDefaultValue("");   // Day 9
            // Day 10: the menu bot. BotEnabled has no database default (off), like AiSuggestReplies.
            e.Property(x => x.BotRegistrationUrl).HasMaxLength(300).HasDefaultValue("");
            e.Property(x => x.BotRenewalUrl).HasMaxLength(300).HasDefaultValue("");
            e.Property(x => x.BotPricing).HasMaxLength(600).HasDefaultValue("");
            e.Property(x => x.BotPricingAr).HasMaxLength(600).HasDefaultValue("");
            // Day 11: the AI texter. TexterEnabled has no database default (off).
            e.Property(x => x.TexterTimeframeQuestion).HasMaxLength(160).HasDefaultValue("");
            e.Property(x => x.TexterBudgetQuestion).HasMaxLength(160).HasDefaultValue("");
            e.Property(x => x.TexterAreaQuestion).HasMaxLength(160).HasDefaultValue("");
            // Day 12: missed-call text-back. MissedCallEnabled has no database default (off).
            e.Property(x => x.MissedCallForwardTo).HasMaxLength(20).HasDefaultValue("");
            e.Property(x => x.MissedCallText).HasMaxLength(320).HasDefaultValue("");
            // Day 13: the voice booking agent. VoiceEnabled has no database default (off). One agent, one workspace.
            e.Property(x => x.VoiceAgentId).HasMaxLength(64).HasDefaultValue("");
            e.HasIndex(x => x.VoiceAgentId).IsUnique().HasFilter("\"VoiceAgentId\" <> ''");
            e.Property(x => x.BookingTitle).HasMaxLength(60).HasDefaultValue("");
            e.Property(x => x.BookingMinutes).HasDefaultValue(60);
            e.Property(x => x.BookingDays).HasDefaultValue(62);
            e.Property(x => x.BookingStartHour).HasDefaultValue(9);
            e.Property(x => x.BookingEndHour).HasDefaultValue(17);
            e.Property(x => x.BookingNoticeHours).HasDefaultValue(2);
            e.Property(x => x.CallListHour).HasDefaultValue(8);   // Day 14; CallListEnabled has no database default (off)
            // Day 31: the assistant; both switches have no database default (off)
            e.Property(x => x.BriefingHour).HasDefaultValue(7);
            e.Property(x => x.ReminderMinutes).HasDefaultValue(60);
            // Day 32: the finance report. FinanceEnabled has no database default (off); a Sunday (0) must be stored as said.
            e.Property(x => x.FinanceDay).HasDefaultValue(1).HasSentinel(1);
            e.Property(x => x.FinanceHour).HasDefaultValue(8);
            e.Property(x => x.ContentFacts).HasMaxLength(4000).HasDefaultValue("");   // Day 33
            // Day 17: one store, one workspace
            e.Property(x => x.ShopDomain).HasMaxLength(120).HasDefaultValue("");
            e.HasIndex(x => x.ShopDomain).IsUnique().HasFilter("\"ShopDomain\" <> ''");
            // Day 18: the store as the Admin API describes it, and the low-stock level
            e.Property(x => x.ShopName).HasMaxLength(120).HasDefaultValue("");
            e.Property(x => x.ShopCurrency).HasMaxLength(3).HasDefaultValue("");
            e.Property(x => x.ShopLocationName).HasMaxLength(120).HasDefaultValue("");
            e.Property(x => x.LowStockAt).HasDefaultValue(10);
            e.Property(x => x.Paused).HasDefaultValueSql("'{}'");   // Day 36
        });

        b.Entity<WorkspaceMember>(e =>
        {
            e.ToTable("workspace_members");
            e.HasIndex(x => new { x.WorkspaceId, x.Email }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.UserId).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(120);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Pipeline>(e =>
        {
            e.ToTable("pipelines");
            e.HasIndex(x => x.WorkspaceId);
            e.Property(x => x.Name).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Stages).WithOne().HasForeignKey(s => s.PipelineId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Stage>(e =>
        {
            e.ToTable("stages");
            e.HasIndex(x => new { x.PipelineId, x.Position });
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Contact>(e =>
        {
            e.ToTable("contacts");
            // Day 4: one contact per email in a workspace; phones are E.164, so equal numbers compare equal.
            e.HasIndex(x => new { x.WorkspaceId, x.Email }).IsUnique().HasFilter("\"Email\" IS NOT NULL");
            e.HasIndex(x => new { x.WorkspaceId, x.Phone });
            e.Property(x => x.FirstName).HasMaxLength(80);
            e.Property(x => x.LastName).HasMaxLength(80);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.Company).HasMaxLength(120);
            e.Property(x => x.Source).HasMaxLength(40);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.TelegramChatId).HasMaxLength(32);
            e.HasIndex(x => new { x.WorkspaceId, x.TelegramChatId });   // Day 6: inbound Telegram finds its contact
            e.HasIndex(x => new { x.WorkspaceId, x.Birthday });         // Day 9: birthday journeys
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Leads).WithOne(l => l.Contact).HasForeignKey(l => l.ContactId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId
                && (CurrentSeatMemberId == null
                    || x.OwnerMemberId == CurrentSeatMemberId
                    || x.Leads.Any(l => l.AssignedMemberId == CurrentSeatMemberId)));
        });

        b.Entity<ContactNote>(e =>   // Day 30
        {
            e.ToTable("contact_notes");
            e.HasIndex(x => new { x.ContactId, x.At });
            e.Property(x => x.Body).HasMaxLength(2000);
            e.Property(x => x.By).HasMaxLength(256);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Lead>(e =>
        {
            e.ToTable("leads");
            e.HasIndex(x => new { x.WorkspaceId, x.StageId });
            e.HasIndex(x => new { x.WorkspaceId, x.AssignedMemberId });
            e.Property(x => x.Title).HasMaxLength(160);
            e.Property(x => x.Source).HasMaxLength(40);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.Value).HasPrecision(14, 2);
            e.Property(x => x.Temperature).HasConversion<string>().HasMaxLength(10).HasDefaultValue(Temperature.Cool);
            e.Property(x => x.ScoreReason).HasMaxLength(200);
            e.Property(x => x.ScoreReasonBy).HasMaxLength(10);
            e.HasIndex(x => new { x.WorkspaceId, x.Temperature });
            // Day 11: the AI texter's answers
            e.Property(x => x.Qualify).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.QualifyAsking).HasMaxLength(12);
            e.Property(x => x.Timeframe).HasMaxLength(120);
            e.Property(x => x.Budget).HasMaxLength(120);
            e.Property(x => x.Area).HasMaxLength(120);
            e.Property(x => x.QualifyReason).HasMaxLength(200);
            e.HasOne(x => x.Stage).WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Pipeline>().WithMany().HasForeignKey(x => x.PipelineId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.AssignedMember).WithMany().HasForeignKey(x => x.AssignedMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId
                && (CurrentSeatMemberId == null || x.AssignedMemberId == CurrentSeatMemberId));
        });

        b.Entity<LeadStageChange>(e =>
        {
            e.ToTable("lead_stage_changes");
            e.HasIndex(x => new { x.LeadId, x.At });
            e.Property(x => x.By).HasMaxLength(256);
            e.HasOne<Lead>().WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<IntakeSource>(e =>
        {
            e.ToTable("intake_sources");
            e.HasIndex(x => x.KeyHash).IsUnique();          // the webhook looks the source up by its key
            e.HasIndex(x => x.WorkspaceId);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.KeyHash).HasMaxLength(64);
            e.Property(x => x.KeyPrefix).HasMaxLength(12);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Pipeline>().WithMany().HasForeignKey(x => x.PipelineId).OnDelete(DeleteBehavior.SetNull);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<IntakeEvent>(e =>
        {
            e.ToTable("intake_events");
            e.HasIndex(x => new { x.WorkspaceId, x.ReceivedAt });
            // A webhook retry carries the same external id: the second one is a Duplicate, never a second lead.
            e.HasIndex(x => new { x.WorkspaceId, x.SourceId, x.ExternalId }).IsUnique().HasFilter("\"ExternalId\" IS NOT NULL");
            e.Property(x => x.Channel).HasMaxLength(20);
            e.Property(x => x.ExternalId).HasMaxLength(120);
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Reason).HasMaxLength(200);
            e.Property(x => x.Summary).HasMaxLength(300);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ScoringRule>(e =>
        {
            e.ToTable("scoring_rules");
            e.HasIndex(x => new { x.WorkspaceId, x.Position });
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Value).HasMaxLength(100);
            e.Property(x => x.Label).HasMaxLength(60);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ConsentRecord>(e =>
        {
            e.ToTable("consent_records");
            e.HasIndex(x => new { x.ContactId, x.Channel, x.At });
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Source).HasMaxLength(80);
            e.Property(x => x.Evidence).HasMaxLength(300);
            e.Property(x => x.By).HasMaxLength(256);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<OutboundMessage>(e =>
        {
            e.ToTable("outbound_messages");
            e.HasIndex(x => new { x.Status, x.NotBefore });           // the send worker's query, across workspaces
            e.HasIndex(x => new { x.ContactId, x.CreatedAt });
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Body).HasMaxLength(4000);                // Day 6: email and WhatsApp replies run longer
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.Property(x => x.Outcome).HasMaxLength(200);
            e.Property(x => x.Subject).HasMaxLength(200);
            e.Property(x => x.ExternalId).HasMaxLength(120);
            e.Property(x => x.TemplateName).HasMaxLength(120);         // Day 9
            e.Property(x => x.TemplateLanguage).HasMaxLength(10);
            e.Property(x => x.TemplateParams).HasMaxLength(1000);
            e.HasIndex(x => x.JourneyEnrollmentId);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // ---- Day 6: inbox ----

        b.Entity<InboxChannel>(e =>
        {
            e.ToTable("inbox_channels");
            e.HasIndex(x => new { x.Channel, x.Address }).IsUnique();   // a webhook finds its workspace by these two
            e.HasIndex(x => x.WorkspaceId);
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Address).HasMaxLength(160);
            e.Property(x => x.Label).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.HasIndex(x => new { x.WorkspaceId, x.ContactId }).IsUnique();   // one thread per contact
            e.HasIndex(x => new { x.WorkspaceId, x.Status, x.LastMessageAt });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.LastPreview).HasMaxLength(160);
            e.Property(x => x.LastDirection).HasConversion<string>().HasMaxLength(4);
            e.Property(x => x.LastChannel).HasConversion<string>().HasMaxLength(10);
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<WorkspaceMember>().WithMany().HasForeignKey(x => x.AssignedMemberId).OnDelete(DeleteBehavior.SetNull);
            // Day 8: the AI's view of the thread
            e.Property(x => x.AiCategory).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.AiUrgency).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.AiMood).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.HumanReason).HasMaxLength(200);
            e.Property(x => x.Summary).HasMaxLength(400);
            e.Property(x => x.AiBy).HasMaxLength(10);
            // Day 10: the menu bot's place in the thread
            e.Property(x => x.BotStage).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.BotLanguage).HasMaxLength(2);
            // A seat sees the threads assigned to it and those of the contacts it can see.
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId
                && (CurrentSeatMemberId == null
                    || x.AssignedMemberId == CurrentSeatMemberId
                    || x.Contact!.OwnerMemberId == CurrentSeatMemberId
                    || x.Contact.Leads.Any(l => l.AssignedMemberId == CurrentSeatMemberId)));
        });

        b.Entity<InboxMessage>(e =>
        {
            e.ToTable("inbox_messages");
            e.HasIndex(x => new { x.ConversationId, x.At });
            e.HasIndex(x => new { x.ContactId, x.Channel, x.Direction, x.At });
            // A webhook retry carries the same provider id: the second copy is ignored.
            e.HasIndex(x => new { x.WorkspaceId, x.Channel, x.ExternalId }).IsUnique().HasFilter("\"ExternalId\" IS NOT NULL");
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(4);
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Subject).HasMaxLength(200);
            e.Property(x => x.Body).HasMaxLength(4000);
            e.Property(x => x.Detail).HasMaxLength(200);
            e.Property(x => x.ExternalId).HasMaxLength(120);
            e.Property(x => x.By).HasMaxLength(256);
            e.Property(x => x.AiCategory).HasConversion<string>().HasMaxLength(12);   // Day 8
            e.Property(x => x.AiUrgency).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.AiMood).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.AiBy).HasMaxLength(10);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ChatSession>(e =>
        {
            e.ToTable("chat_sessions");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.VisitorName).HasMaxLength(80);
            e.Property(x => x.VisitorEmail).HasMaxLength(256);
            e.HasOne<InboxChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // ---- Day 8: AI on messages ----

        b.Entity<ReplyDraft>(e =>
        {
            e.ToTable("reply_drafts");
            e.HasIndex(x => new { x.WorkspaceId, x.Status, x.CreatedAt });   // the approval queue, and the Messaging alert's count
            e.HasIndex(x => new { x.ConversationId, x.Status });
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Body).HasMaxLength(4000);
            e.Property(x => x.Model).HasMaxLength(80);
            e.Property(x => x.ReviewedBy).HasMaxLength(256);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.Subject).HasMaxLength(200);   // Day 14
            e.Property(x => x.Check).HasConversion<string>().HasMaxLength(10);   // Day 27
            e.Property(x => x.CheckedBy).HasMaxLength(80);
            e.Property(x => x.CheckNote).HasMaxLength(200);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<AiEvalRun>(e =>
        {
            e.ToTable("ai_eval_runs");
            e.HasIndex(x => new { x.WorkspaceId, x.At });
            e.Property(x => x.By).HasMaxLength(256);
            e.Property(x => x.Engine).HasMaxLength(80);
            e.Property(x => x.Details).HasMaxLength(20000);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // ---- Day 9: journeys ----

        b.Entity<Journey>(e =>
        {
            e.ToTable("journeys");
            e.HasIndex(x => new { x.WorkspaceId, x.Active });
            e.Property(x => x.Key).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.TagFilter).HasMaxLength(60);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Pipeline>().WithMany().HasForeignKey(x => x.PipelineId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Stage>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Steps).WithOne().HasForeignKey(s => s.JourneyId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<JourneyStep>(e =>
        {
            e.ToTable("journey_steps");
            e.HasIndex(x => new { x.JourneyId, x.Position });
            e.Property(x => x.Action).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Subject).HasMaxLength(200);
            e.Property(x => x.Body).HasMaxLength(1000);
            e.Property(x => x.WhatsAppTemplate).HasMaxLength(120);
            e.Property(x => x.TemplateLanguage).HasMaxLength(10);
            e.Property(x => x.TemplateParams).HasMaxLength(200);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<JourneyEnrollment>(e =>
        {
            e.ToTable("journey_enrollments");
            e.HasIndex(x => new { x.JourneyId, x.TriggerKey }).IsUnique();   // one enrolment per event
            e.HasIndex(x => new { x.Status, x.NextAt });                     // the worker's query, across workspaces
            e.HasIndex(x => new { x.ContactId, x.Status });
            e.Property(x => x.TriggerKey).HasMaxLength(80);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.EndReason).HasMaxLength(200);
            e.HasOne<Journey>().WithMany().HasForeignKey(x => x.JourneyId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<JourneyEvent>(e =>
        {
            e.ToTable("journey_events");
            e.HasIndex(x => new { x.WorkspaceId, x.At });
            e.HasIndex(x => x.JourneyId);
            e.Property(x => x.Outcome).HasMaxLength(12);
            e.Property(x => x.Detail).HasMaxLength(300);
            e.HasOne<JourneyEnrollment>().WithMany().HasForeignKey(x => x.EnrollmentId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 12: calls
        b.Entity<CallLog>(e =>
        {
            e.ToTable("calls");
            e.HasIndex(x => new { x.WorkspaceId, x.At });
            e.HasIndex(x => new { x.WorkspaceId, x.ContactId, x.At });
            e.HasIndex(x => x.ExternalId).IsUnique();
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.From).HasMaxLength(20);
            e.Property(x => x.To).HasMaxLength(20);
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Reason).HasMaxLength(60);
            e.Property(x => x.TextBack).HasMaxLength(200);
            e.Property(x => x.Agent).HasMaxLength(30);   // Day 13
            // Day 14: the post-call summary
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Summary).HasMaxLength(1000);
            e.Property(x => x.Transcript).HasMaxLength(16000);
            e.Property(x => x.Result).HasMaxLength(10);
            e.Property(x => x.CallerName).HasMaxLength(120);
            e.Property(x => x.Intent).HasMaxLength(160);
            e.Property(x => x.Timeframe).HasMaxLength(120);
            e.Property(x => x.Interest).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.FollowedUpBy).HasMaxLength(80);
            e.Property(x => x.AnalysedBy).HasMaxLength(10);
            e.Property(x => x.AiCostUsd).HasPrecision(12, 6);   // Day 15
            e.Property(x => x.AnalysisNote).HasMaxLength(200);
            e.HasIndex(x => new { x.WorkspaceId, x.FollowUp, x.FollowedUpAt });
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 13: bookings. The partial unique index is the diary: two Booked rows can't start at the same moment,
        // even when two callers take the same slot at once.
        b.Entity<Booking>(e =>
        {
            e.ToTable("bookings");
            e.HasIndex(x => new { x.WorkspaceId, x.StartsAt }).IsUnique().HasFilter("\"Status\" = 'Booked'");
            e.HasIndex(x => new { x.WorkspaceId, x.ContactId, x.StartsAt });
            e.Property(x => x.Title).HasMaxLength(60);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.By).HasMaxLength(80);
            e.Property(x => x.Notes).HasMaxLength(300);
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.CancelledBy).HasMaxLength(80);
            e.Property(x => x.ReminderNote).HasMaxLength(200);   // Day 31
            e.HasOne(x => x.Contact).WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 31: the team's own events, and one briefing per workspace and day (the unique index is the "once a day")
        b.Entity<TeamEvent>(e =>
        {
            e.ToTable("team_events");
            e.HasIndex(x => new { x.WorkspaceId, x.StartsAt });
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Place).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Property(x => x.By).HasMaxLength(80);
            e.Property(x => x.ReminderNote).HasMaxLength(200);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<Briefing>(e =>
        {
            e.ToTable("briefings");
            e.HasIndex(x => new { x.WorkspaceId, x.Day }).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.By).HasMaxLength(80);
            e.Property(x => x.Opening).HasMaxLength(500);
            e.Property(x => x.Body).HasMaxLength(8000);
            e.Property(x => x.WrittenBy).HasMaxLength(10);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.Result).HasMaxLength(400);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 32: one finance report per workspace and week; one row per voice note
        b.Entity<FinanceReport>(e =>
        {
            e.ToTable("finance_reports");
            e.HasIndex(x => new { x.WorkspaceId, x.WeekStart }).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.By).HasMaxLength(80);
            e.Property(x => x.Opening).HasMaxLength(500);
            e.Property(x => x.Body).HasMaxLength(8000);
            e.Property(x => x.Result).HasMaxLength(400);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<VoiceTask>(e =>
        {
            e.ToTable("voice_tasks");
            e.HasIndex(x => new { x.WorkspaceId, x.ExternalId }).IsUnique();
            e.Property(x => x.ExternalId).HasMaxLength(80);
            e.Property(x => x.FileId).HasMaxLength(300);
            e.Property(x => x.MimeType).HasMaxLength(60);
            e.Property(x => x.By).HasMaxLength(80);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Transcript).HasMaxLength(4000);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Details).HasMaxLength(2000);
            e.Property(x => x.AsanaId).HasMaxLength(40);
            e.Property(x => x.AsanaUrl).HasMaxLength(300);
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ContentSlot>(e =>
        {
            e.ToTable("content_slots");
            e.HasIndex(x => x.WorkspaceId);
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Format).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.Language).HasMaxLength(2);
            e.Property(x => x.Theme).HasMaxLength(200);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<ContentPost>(e =>
        {
            e.ToTable("content_posts");
            // the duplicate check: a week planned twice has each slot once a day
            e.HasIndex(x => new { x.WorkspaceId, x.Day, x.SlotId }).IsUnique();
            e.HasIndex(x => x.Status).HasFilter("\"Status\" = 'Waiting'");
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Format).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Language).HasMaxLength(2);
            e.Property(x => x.Theme).HasMaxLength(200);
            e.Property(x => x.Topic).HasMaxLength(160);
            e.Property(x => x.Caption).HasMaxLength(4000);
            e.Property(x => x.Hashtags).HasMaxLength(300);
            e.Property(x => x.Script).HasMaxLength(16000);
            e.Property(x => x.Wish).HasMaxLength(300);
            e.Property(x => x.By).HasMaxLength(12);
            e.Property(x => x.Problem).HasMaxLength(300);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.Model).HasMaxLength(80);
            e.Property(x => x.CheckedBy).HasMaxLength(80);
            e.Property(x => x.AiCostUsd).HasPrecision(12, 6);
            e.Property(x => x.PlannedBy).HasMaxLength(80);
            e.Property(x => x.DecidedBy).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ClipVideo>(e =>
        {
            e.ToTable("clip_videos");
            e.HasIndex(x => x.WorkspaceId);
            e.HasIndex(x => x.Status).HasFilter("\"Status\" = 'Waiting'");
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Title).HasMaxLength(160);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Wish).HasMaxLength(300);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.Model).HasMaxLength(80);
            e.Property(x => x.AiCostUsd).HasPrecision(12, 6);
            e.Property(x => x.AddedBy).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<Clip>(e =>
        {
            e.ToTable("clips");
            e.HasIndex(x => x.WorkspaceId);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Title).HasMaxLength(100);
            e.Property(x => x.Hook).HasMaxLength(60);
            e.Property(x => x.Caption).HasMaxLength(500);
            e.Property(x => x.Hashtags).HasMaxLength(300);
            e.Property(x => x.Why).HasMaxLength(200);
            e.Property(x => x.By).HasMaxLength(12);
            e.Property(x => x.Problem).HasMaxLength(300);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.CheckedBy).HasMaxLength(80);
            e.Property(x => x.DecidedBy).HasMaxLength(80);
            e.HasOne<ClipVideo>().WithMany().HasForeignKey(x => x.VideoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<SeoSite>(e =>
        {
            e.ToTable("seo_sites");
            e.HasIndex(x => new { x.WorkspaceId, x.Address }).IsUnique();
            e.Property(x => x.Address).HasMaxLength(400);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.AddedBy).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<SeoAudit>(e =>
        {
            e.ToTable("seo_audits");
            e.HasIndex(x => new { x.SiteId, x.At });
            e.Property(x => x.Problem).HasMaxLength(300);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.Model).HasMaxLength(80);
            e.Property(x => x.AiCostUsd).HasPrecision(12, 6);
            e.HasOne<SeoSite>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<Rival>(e =>
        {
            e.ToTable("rivals");
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.AddedBy).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<RivalReading>(e =>
        {
            e.ToTable("rival_readings");
            e.HasIndex(x => new { x.RivalId, x.Url, x.Week }).IsUnique();
            e.Property(x => x.Url).HasMaxLength(400);
            e.HasOne<Rival>().WithMany().HasForeignKey(x => x.RivalId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<RivalReport>(e =>
        {
            e.ToTable("rival_reports");
            e.HasIndex(x => new { x.WorkspaceId, x.Week }).IsUnique();   // one summary a week, however many copies of the service run
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.By).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.Model).HasMaxLength(80);
            e.Property(x => x.CheckedBy).HasMaxLength(80);
            e.Property(x => x.AiCostUsd).HasPrecision(12, 6);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 36: the war room. One open pause for each automation, one open incident for each cause, each failure counted once.
        b.Entity<AutomationPause>(e =>
        {
            e.ToTable("automation_pauses");
            e.HasIndex(x => new { x.WorkspaceId, x.Key }).IsUnique().HasFilter("\"ResumedAt\" IS NULL");
            e.HasIndex(x => new { x.WorkspaceId, x.PausedAt });
            e.Property(x => x.Key).HasMaxLength(60);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.PausedBy).HasMaxLength(120);
            e.Property(x => x.Reason).HasMaxLength(200);
            e.Property(x => x.ResumedBy).HasMaxLength(120);
            e.Property(x => x.Outcome).HasMaxLength(300);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<Incident>(e =>
        {
            e.ToTable("incidents");
            e.HasIndex(x => new { x.WorkspaceId, x.Key }).IsUnique().HasFilter("\"Status\" = 'Open' AND \"Key\" <> ''");
            e.HasIndex(x => new { x.WorkspaceId, x.Status, x.OpenedAt });
            e.Property(x => x.Key).HasMaxLength(80);
            e.Property(x => x.Title).HasMaxLength(160);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.OpenedBy).HasMaxLength(120);
            e.Property(x => x.ClosedBy).HasMaxLength(120);
            e.Property(x => x.Cause).HasMaxLength(500);
            e.Property(x => x.AlertNote).HasMaxLength(200);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<IncidentNote>(e =>
        {
            e.ToTable("incident_notes");
            e.HasIndex(x => new { x.IncidentId, x.At });
            e.Property(x => x.By).HasMaxLength(120);
            e.Property(x => x.Text).HasMaxLength(500);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<IncidentFailure>(e =>
        {
            e.ToTable("incident_failures");
            e.HasIndex(x => new { x.WorkspaceId, x.Kind, x.RefId, x.At }).IsUnique();
            e.HasIndex(x => new { x.IncidentId, x.At });
            e.Property(x => x.Kind).HasMaxLength(12);
            e.Property(x => x.RefId).HasMaxLength(40);
            e.Property(x => x.What).HasMaxLength(200);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 37: client packs. An item of the checklist is ticked once.
        b.Entity<ClientPack>(e =>
        {
            e.ToTable("client_packs");
            e.HasIndex(x => new { x.WorkspaceId, x.UpdatedAt });
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Client).HasMaxLength(120);
            e.Property(x => x.Hours).HasPrecision(9, 2);
            e.Property(x => x.HourUsd).HasPrecision(9, 2);
            e.Property(x => x.Stack).HasMaxLength(20);
            e.Property(x => x.StackWhy).HasMaxLength(300);
            e.Property(x => x.StackBy).HasMaxLength(120);
            e.Property(x => x.CreatedBy).HasMaxLength(120);
            e.Property(x => x.UpdatedBy).HasMaxLength(120);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<ClientPackTick>(e =>
        {
            e.ToTable("client_pack_ticks");
            e.HasIndex(x => new { x.PackId, x.Item }).IsUnique();
            e.Property(x => x.Item).HasMaxLength(30);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.By).HasMaxLength(120);
            e.HasOne<ClientPack>().WithMany().HasForeignKey(x => x.PackId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 17: the Shopify webhook pipeline. The unique delivery id is the duplicate check: a delivery Shopify sends
        // twice is stored once. The worker reads by (Status, NextAttemptAt).
        b.Entity<CommerceEvent>(e =>
        {
            e.ToTable("commerce_events");
            e.HasIndex(x => new { x.WorkspaceId, x.Source, x.DeliveryId }).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => new { x.WorkspaceId, x.ReceivedAt });
            e.Property(x => x.Source).HasMaxLength(20);
            e.Property(x => x.DeliveryId).HasMaxLength(100);
            e.Property(x => x.EventId).HasMaxLength(100);
            e.Property(x => x.Topic).HasMaxLength(60);
            e.Property(x => x.Shop).HasMaxLength(120);
            e.Property(x => x.ResourceId).HasMaxLength(40);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Product>(e =>
        {
            e.ToTable("products");
            e.HasIndex(x => new { x.WorkspaceId, x.ExternalId }).IsUnique();
            e.Property(x => x.Title).HasMaxLength(255);
            e.Property(x => x.Handle).HasMaxLength(255);
            e.Property(x => x.Vendor).HasMaxLength(120);
            e.Property(x => x.ProductType).HasMaxLength(120);
            e.Property(x => x.Status).HasMaxLength(20);
            e.HasMany(x => x.Variants).WithOne().HasForeignKey(v => v.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ProductVariant>(e =>
        {
            e.ToTable("product_variants");
            e.HasIndex(x => new { x.WorkspaceId, x.ExternalId }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Sku });
            e.HasIndex(x => new { x.WorkspaceId, x.InventoryItemId });   // Day 18: inventory_levels/update finds its variant
            e.Property(x => x.Title).HasMaxLength(255);
            e.Property(x => x.Sku).HasMaxLength(100);
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ShopOrder>(e =>
        {
            e.ToTable("orders");
            e.HasIndex(x => new { x.WorkspaceId, x.ExternalId }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.PlacedAt });
            e.HasIndex(x => x.ContactId);
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.FinancialStatus).HasMaxLength(30);
            e.Property(x => x.FulfillmentStatus).HasMaxLength(30);
            e.Property(x => x.Subtotal).HasPrecision(12, 2);
            e.Property(x => x.Discounts).HasPrecision(12, 2);
            e.Property(x => x.Total).HasPrecision(12, 2);
            e.Property(x => x.Refunded).HasPrecision(12, 2);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<ShopOrderLine>(e =>
        {
            e.ToTable("order_lines");
            e.Property(x => x.Title).HasMaxLength(255);
            e.Property(x => x.Sku).HasMaxLength(100);
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 19: lots. A lot keeps its variant's id without a foreign key, so a variant the store deletes never blocks a
        // sync and the lot's trace stays for a recall.
        b.Entity<Lot>(e =>
        {
            e.ToTable("lots");
            e.HasIndex(x => new { x.WorkspaceId, x.Code }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.VariantId, x.Status });
            e.Property(x => x.Code).HasMaxLength(40);
            e.Property(x => x.Supplier).HasMaxLength(120);
            e.Property(x => x.SupplierRef).HasMaxLength(80);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.RecallReason).HasMaxLength(300);
            e.Property(x => x.RecalledBy).HasMaxLength(120);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Ignore(x => x.Remaining);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<LotAllocation>(e =>
        {
            e.ToTable("lot_allocations");
            e.HasIndex(x => new { x.OrderLineId, x.LotId }).IsUnique();
            e.HasIndex(x => x.LotId);
            e.HasIndex(x => x.OrderId);
            e.HasOne<Lot>().WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ShopOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<RecallNotice>(e =>
        {
            e.ToTable("recall_notices");
            e.HasIndex(x => new { x.LotId, x.ContactId, x.Channel });
            e.Property(x => x.Channel).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Verdict).HasMaxLength(20);
            e.Property(x => x.Reason).HasMaxLength(200);
            e.Property(x => x.By).HasMaxLength(120);
            e.HasOne<Lot>().WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 20: reps and their commissions, wholesale accounts
        b.Entity<SalesRep>(e =>
        {
            e.ToTable("sales_reps");
            e.HasIndex(x => new { x.WorkspaceId, x.Code }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Code).HasMaxLength(30);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Commission>(e =>
        {
            e.ToTable("commissions");
            e.HasIndex(x => x.OrderId).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.RepId, x.Status });
            e.Property(x => x.Via).HasMaxLength(60);
            e.Property(x => x.Percent).HasPrecision(5, 2);
            e.Property(x => x.Basis).HasPrecision(12, 2);
            e.Property(x => x.Amount).HasPrecision(12, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.PaidBy).HasMaxLength(120);
            e.HasOne<ShopOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SalesRep>().WithMany().HasForeignKey(x => x.RepId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<WholesaleAccount>(e =>
        {
            e.ToTable("wholesale_accounts");
            e.HasIndex(x => new { x.WorkspaceId, x.ContactId }).IsUnique();
            e.Property(x => x.BusinessName).HasMaxLength(120);
            e.Property(x => x.Terms).HasMaxLength(40);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.HasOne<Contact>().WithMany().HasForeignKey(x => x.ContactId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SalesRep>().WithMany().HasForeignKey(x => x.RepId).OnDelete(DeleteBehavior.SetNull);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        // Day 22: payments and access. A payment link (LinkId) and a Razorpay payment (PaymentId) each belong to one record, and a
        // record has at most one grant: the business-level duplicate check behind the queue's event-id check.
        b.Entity<AccessOffer>(e =>
        {
            e.ToTable("access_offers");
            e.HasIndex(x => new { x.WorkspaceId, x.Name }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<PaymentRecord>(e =>
        {
            e.ToTable("payments");
            e.HasIndex(x => new { x.WorkspaceId, x.LinkId }).IsUnique().HasFilter("\"LinkId\" IS NOT NULL");
            e.HasIndex(x => new { x.WorkspaceId, x.PaymentId }).IsUnique().HasFilter("\"PaymentId\" IS NOT NULL");
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            e.Property(x => x.OfferName).HasMaxLength(120);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.LinkId).HasMaxLength(40);
            e.Property(x => x.LinkUrl).HasMaxLength(200);
            e.Property(x => x.PaymentId).HasMaxLength(40);
            e.Property(x => x.Method).HasMaxLength(20);
            e.Property(x => x.LastError).HasMaxLength(300);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.HasOne<AccessOffer>().WithMany().HasForeignKey(x => x.OfferId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
        b.Entity<AccessGrant>(e =>
        {
            e.ToTable("access_grants");
            e.HasIndex(x => x.PaymentId).IsUnique().HasFilter("\"PaymentId\" IS NOT NULL");
            e.HasIndex(x => new { x.WorkspaceId, x.Status, x.OfferId });
            e.Property(x => x.OfferName).HasMaxLength(120);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.RevokedReason).HasMaxLength(200);
            e.Property(x => x.RevokedBy).HasMaxLength(256);
            e.Property(x => x.Provider).HasMaxLength(120);
            e.Property(x => x.ProviderState).HasMaxLength(10);
            e.Property(x => x.ProviderNote).HasMaxLength(300);
            e.HasOne<AccessOffer>().WithMany().HasForeignKey(x => x.OfferId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PaymentRecord>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<DiscountSuggestion>(e =>
        {
            e.ToTable("discount_suggestions");
            e.HasIndex(x => new { x.WorkspaceId, x.Code }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.ProductId, x.Status });
            e.Property(x => x.ProductTitle).HasMaxLength(255);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Code).HasMaxLength(40);
            e.Property(x => x.Reason).HasMaxLength(400);
            e.Property(x => x.Pitch).HasMaxLength(200);
            e.Property(x => x.By).HasMaxLength(10);
            e.Property(x => x.Model).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.AiCostUsd).HasPrecision(12, 6);
            e.Property(x => x.ReviewedBy).HasMaxLength(120);
            e.Property(x => x.ReviewNote).HasMaxLength(200);
            e.Property(x => x.ShopifyDiscountId).HasMaxLength(120);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardWorkspace();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardWorkspace();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// A new workspace-owned row gets the current workspace; any write to another workspace's row,
    /// or any move of a row to another workspace, throws. Last line of defence behind the endpoints.
    private void GuardWorkspace()
    {
        foreach (var entry in ChangeTracker.Entries<IWorkspaceOwned>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;
            if (!access.IsSet)
                throw new InvalidOperationException("No workspace is selected, so workspace data cannot be saved.");
            if (entry.State == EntityState.Added && entry.Entity.WorkspaceId == Guid.Empty)
                entry.Entity.WorkspaceId = access.WorkspaceId;
            if (entry.Entity.WorkspaceId != access.WorkspaceId
                || (entry.State == EntityState.Modified && entry.Property(nameof(IWorkspaceOwned.WorkspaceId)).IsModified))
                throw new InvalidOperationException(
                    $"Refused to save {entry.Entity.GetType().Name}: it belongs to another workspace.");
        }
    }
}
