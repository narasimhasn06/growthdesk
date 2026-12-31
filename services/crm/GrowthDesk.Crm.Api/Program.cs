using System.Security.Claims;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Bot;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Calls;
using GrowthDesk.Crm.Api.ClientPacks;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Finance;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Crm.Api.Journeys;
using GrowthDesk.Crm.Api.Research;
using GrowthDesk.Crm.Api.Scoring;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Crm.Api.Voice;
using GrowthDesk.Crm.Api.WarRoom;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Errors;
using GrowthDesk.Shared.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Serilog;
using GrowthDesk.Crm.Api.Payments;
using GrowthDesk.Crm.Api.Automations;

// CRM service. Day 3: workspaces (tenants), members and roles, pipelines and stages, contacts and leads.
// Day 4: lead intake (webhooks, samples, CSV import), E.164 phones, de-duplication, tags, round-robin routing.
// Day 5: lead scoring (rules, with an optional AI one-line reason), consent per channel, opt-out on any channel
// stops all channels, texting hours in the contact's time zone, and the deferred-send outbox.
// Day 6: the unified inbox - one conversation per contact across email, SMS, WhatsApp, Telegram and web chat. The
// Messaging service receives the webhooks and does the sending (ADR 0003); replies still pass the Day 5 send check.
// Day 8: AI on every inbound message - category, urgency, mood, a thread summary and a suggested reply that waits in an
// approval queue; personal data masked first, "needs a person" rules, and an evaluation set with a score.
// Day 9: journeys - timed messages started by a new lead (speed-to-lead), a stage move or a birthday, sent through the
// same send check, with "tell the team" steps posted to n8n (ADR 0005); WhatsApp templates; dashboard v1.
// Day 10: a bilingual WhatsApp and Telegram menu bot. Day 11: the AI texter, which asks a new lead three questions and
// hands the thread to a person on rules, with team alerts to Telegram and Slack through the Messaging service.
// Day 12: missed-call text-back - calls to the Twilio number ring the team first; a missed one gets an SMS.
// Day 17: commerce (ADR 0006) - Shopify webhooks checked, stored once per delivery and applied by a worker with
// retries: orders, refunds, products and customers, with marketing consent as Shopify reports it.
// Day 18: the Shopify Admin API - sync the store and its catalogue, set stock (guarded against changes made in the store
// meanwhile), stock webhooks, low-stock levels, and totals kept per currency.
var builder = WebApplication.CreateBuilder(args);
builder.AddGrowthDeskLogging<CrmDb>("crm");
builder.Services.AddScoped<WorkspaceAccess>();
builder.Services.AddScoped<IntakeService>();
builder.Services.AddDbContext<CrmDb>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Crm"),
    npg => npg.MigrationsHistoryTable("__EFMigrationsHistory", "crm")));
builder.Services.AddGrowthDeskJwt(builder.Configuration);
builder.Services.AddGrowthDeskErrors();
builder.Services.AddGrowthDeskAudit<CrmDb>();
builder.Services.AddSingleton(TimeProvider.System);

// Day 5: scoring and consent
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.AddTransient<BusyRetryHandler>();   // Day 27: a busy model is tried again
builder.Services.AddHttpClient(AiScoreExplainer.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(45)).AddHttpMessageHandler<BusyRetryHandler>();
builder.Services.AddSingleton<IScoreExplainer, AiScoreExplainer>();
builder.Services.AddSingleton<ExplainQueue>();
builder.Services.AddScoped<ScoringService>();
builder.Services.AddScoped<ConsentService>();
builder.Services.AddScoped<DryRunSender>();

// Day 6: inbox. The outbox sends through the Messaging service when Messaging:BaseUrl and Internal:Key are set.
builder.Services.AddScoped<InboxService>();
builder.Services.AddScoped<IOutboundSender, ChannelSender>();
builder.Services.AddHttpClient(ChannelSender.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<OutboxProcessor>();
builder.Services.AddSingleton<OutboxSignal>();   // Day 10: replies leave within seconds
builder.Services.AddHostedService<ScoreWorker>();
builder.Services.AddHostedService<DeferredSendWorker>();

// Day 8: AI on messages, through Microsoft.Extensions.AI's IChatClient (Gemini by default, Claude by config).
builder.Services.AddSingleton<IChatClient, GrowthDeskChatClient>();
builder.Services.AddSingleton<AiBudget>();
builder.Services.AddSingleton<MessageAnalyzer>();
builder.Services.AddSingleton<DraftChecker>();   // Day 27: a second model checks drafts before they wait for approval
builder.Services.AddSingleton<MessageAiQueue>();
builder.Services.AddScoped<MessageAiService>();
builder.Services.AddHostedService<MessageAiWorker>();

// Day 9: journeys and the dashboard
builder.Services.AddHttpClient(N8nJourneyNotifier.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddScoped<IJourneyNotifier, N8nJourneyNotifier>();
builder.Services.AddSingleton<JourneyEngine>();
builder.Services.AddHostedService<JourneyWorker>();

// Day 11: the AI texter and team alerts
builder.Services.AddSingleton<TexterQueue>();
builder.Services.AddSingleton<TexterReader>();
builder.Services.AddScoped<TexterService>();
builder.Services.AddHttpClient(TeamAlerts.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddScoped<ITeamAlerts, TeamAlerts>();
builder.Services.AddHostedService<TexterWorker>();

// Day 12: calls
builder.Services.AddScoped<CallService>();
builder.Services.AddScoped<BookingService>();   // Day 13: the booking diary and the voice agent's tools
// Day 14: call summaries (post-call webhook → analysis → follow-up draft) and the morning call list
builder.Services.AddSingleton<CallAnalyzer>();
builder.Services.AddSingleton<CallAiQueue>();
builder.Services.AddScoped<VoiceCallService>();
builder.Services.AddScoped<CallListService>();
builder.Services.AddHostedService<CallAiWorker>();
builder.Services.AddHostedService<CallListWorker>();

// Day 17: the Shopify webhook pipeline (Commerce/CommercePipeline.cs)
builder.Services.AddSingleton<CommerceSignal>();
builder.Services.AddSingleton<CommerceProcessor>();
builder.Services.AddScoped<CommerceInbox>();
builder.Services.AddScoped<CommerceHandler>();
builder.Services.AddHostedService<CommerceWorker>();
// Day 18: the Shopify Admin API (Commerce/ShopifyAdmin.cs): sync and stock
builder.Services.AddHttpClient(ShopifyAdminClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<IShopifyAdmin, ShopifyAdminClient>();
builder.Services.AddScoped<CommerceSync>();
builder.Services.AddScoped<LotService>();   // Day 19: lots, the trace and the recall
builder.Services.AddScoped<WholesaleService>();   // Day 20: reps, commissions, wholesale reorders
// Day 22: payments and access (Payments/): Razorpay links, its webhooks through the commerce queue, the access provider
builder.Services.AddHttpClient(RazorpayClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<IRazorpay, RazorpayClient>();
builder.Services.AddHttpClient(WebhookAccessProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<IAccessProvider, WebhookAccessProvider>();
builder.Services.AddScoped<AccessKeeper>();
builder.Services.AddScoped<PaymentHandler>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<AutomationService>();   // Day 23: n8n, Zapier and Make flows
builder.Services.AddHostedService<WholesaleWorker>();
builder.Services.AddSingleton<DiscountWriter>();      // Day 21: AI discount suggestions
builder.Services.AddScoped<DiscountService>();
builder.Services.AddHostedService<DiscountWorker>();

// Day 31: the executive assistant (Assistant/): the morning briefing, and a reminder before every event
builder.Services.AddSingleton<BriefingWriter>();
builder.Services.AddScoped<BriefingService>();
builder.Services.AddScoped<ReminderService>();
builder.Services.AddSingleton<AssistantPasses>();
builder.Services.AddHostedService<AssistantWorker>();

// Day 32: the weekly finance report from Zoho Books (Finance/), and voice notes that become Asana tasks (Voice/)
builder.Services.Configure<ZohoOptions>(builder.Configuration.GetSection("Zoho"));
builder.Services.AddHttpClient(ZohoBooksClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<IBooks, ZohoBooksClient>();
builder.Services.AddScoped<FinanceService>();
builder.Services.Configure<AsanaOptions>(builder.Configuration.GetSection("Asana"));
builder.Services.AddHttpClient(AsanaClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<ITaskBoard, AsanaClient>();
builder.Services.AddHttpClient(VoiceFiles.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(45));
builder.Services.AddSingleton<IVoiceFiles, VoiceFiles>();
builder.Services.AddSingleton<VoiceReader>();
builder.Services.AddSingleton<VoiceSignal>();
builder.Services.AddScoped<VoiceTaskService>();
builder.Services.AddSingleton<VoicePasses>();
builder.Services.AddHostedService<VoiceWorker>();

// Day 33: the content calendar (Content/): captions and video scripts, written by the AI, approved by a person, posted by nobody here
builder.Services.AddSingleton<ContentWriter>();
builder.Services.AddSingleton<ContentSignal>();
builder.Services.AddScoped<ContentService>();
builder.Services.AddSingleton<ClipPicker>();       // Day 34: short clips from a long video, worked off by the same worker
builder.Services.AddScoped<ClipService>();
builder.Services.AddSingleton<ContentPasses>();
builder.Services.AddHostedService<ContentWorker>();

// Day 35: website checks and the competitor watch (Research/): public pages only, every finding with its proof
builder.Services.AddHttpClient(PageReader.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(PageReader.Handler);
builder.Services.AddSingleton<IPageReader, PageReader>();
builder.Services.AddSingleton<SiteCrawler>();
builder.Services.AddSingleton<ResearchWriter>();
builder.Services.AddSingleton<ResearchSignal>();
builder.Services.AddScoped<SeoService>();
builder.Services.AddScoped<RivalService>();
builder.Services.AddSingleton<ResearchPasses>();
builder.Services.AddHostedService<ResearchWorker>();

// Day 36: the war room (WarRoom/): what failed, replay, pause and resume, and the incident log
builder.Services.AddScoped<PauseService>();
builder.Services.AddScoped<ReplayService>();
builder.Services.AddScoped<IncidentWatcher>();
builder.Services.AddSingleton<WarRoomSignal>();
builder.Services.AddSingleton<WarRoomPasses>();
builder.Services.AddHostedService<WarRoomWorker>();

var app = builder.Build();

app.UseCorrelationId();
app.UseGrowthDeskErrors();
app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

// Smoke check kept from Day 1: the home page's service card and the gateway tests use it.
app.MapGet("/api/crm/ping", (ClaimsPrincipal user) => Results.Ok(new
{
    service = "crm",
    user = user.FindFirstValue("email") ?? user.FindFirstValue("sub"),
    roles = user.FindAll("role").Select(r => r.Value).ToArray()
})).RequireAuthorization(Policies.Read);

var workspace = app.MapWorkspaceEndpoints();
workspace.MapPipelineEndpoints();
workspace.MapContactEndpoints();
workspace.MapLeadEndpoints();
workspace.MapNoteEndpoints();       // Day 30: notes on a contact, and drafts written in Claude
workspace.MapIntakeEndpoints();
workspace.MapScoringEndpoints();
workspace.MapConsentEndpoints();
workspace.MapInboxEndpoints();
workspace.MapAiEndpoints();
workspace.MapJourneyEndpoints();
workspace.MapDashboardEndpoints();
workspace.MapBotEndpoints();     // Day 10: the WhatsApp and Telegram menu bot
workspace.MapTexterEndpoints();  // Day 11: the AI texter
workspace.MapCallEndpoints();    // Day 12: missed-call text-back
workspace.MapBookingEndpoints(); // Day 13: bookings and the voice agent's settings
workspace.MapVoiceCallEndpoints(); // Day 14: call summaries and the call list
workspace.MapWholesaleEndpoints(); // Day 20: reps, commissions and wholesale accounts
workspace.MapDiscountEndpoints();  // Day 21: AI discount suggestions
workspace.MapPaymentEndpoints();   // Day 22: offers, payment links and access
workspace.MapAutomationEndpoints();   // Day 23: automation flows and test sends
workspace.MapAgentEndpoints();        // Day 28: a message from the AI agents to the team
workspace.MapAssistantEndpoints();    // Day 31: the briefing, team events and reminders
workspace.MapFinanceEndpoints();      // Day 32: the finance report and the voice notes, for managers
workspace.MapContentEndpoints();      // Day 33: the content calendar
workspace.MapClipEndpoints();         // Day 34: short clips
workspace.MapResearchEndpoints();     // Day 35: website checks and competitors
workspace.MapWarRoomEndpoints();      // Day 36: failures, replay, pause and resume, incidents
workspace.MapClientPackEndpoints();   // Day 37: client packs: questionnaire, comparison, costs, handover
workspace.MapLotEndpoints();       // Day 19: supplier lots and recalls
workspace.MapCommerceEndpoints();  // Day 17: the store, orders, products and the webhook log
app.MapHookEndpoints();   // public: /api/hooks/{ws}, guarded by the source key
app.MapConsentHooks();    // public: /api/hooks/{ws}/opt-out, an n8n/API source key
app.MapCallHooks();       // Day 12: /internal/calls/* (Messaging service, Twilio Voice)
app.MapVoiceHooks();      // Day 13: public /api/hooks/voice/*, the ElevenLabs agent's tools (X-Voice-Key)
app.MapPostCallHook();    // Day 14: public /api/hooks/voice/post-call, ElevenLabs' post-call webhook (HMAC signed)
app.MapShopifyHooks();    // Day 17: public /api/hooks/shopify/{ws}, Shopify's webhooks (HMAC signed with the store's secret)
app.MapRazorpayHooks();   // Day 22: public /api/hooks/razorpay/{ws}, Razorpay's webhooks (HMAC signed with the webhook secret)
app.MapVoiceTaskHook();   // Day 32: /internal/assistant/voice (Messaging service, the team's voice notes)
app.MapInboxHooks();      // Day 6: /internal/inbox/* (Messaging service, shared key) and /api/hooks/{ws}/chat/* (widget)

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<CrmDb>().Database.MigrateAsync();
await CrmSeeder.RunAsync(app.Services, app.Configuration);
await CrmSeeder.UpgradeToDay4Async(app.Services);
await CrmSeeder.UpgradeToDay5Async(app.Services);
await InboxSeeder.UpgradeToDay6Async(app.Services, app.Configuration);
await AiSeeder.UpgradeToDay8Async(app.Services);
await JourneySeeder.UpgradeToDay9Async(app.Services);
await BotSeeder.UpgradeToDay10Async(app.Services);
await TexterSeeder.UpgradeToDay11Async(app.Services);
await CallSeeder.UpgradeToDay12Async(app.Services);
await BookingSeeder.UpgradeToDay13Async(app.Services, app.Configuration);
await CallSeeder.UpgradeToDay14Async(app.Services);
await CommerceSeeder.UpgradeToDay17Async(app.Services, app.Configuration);
await AssistantSeeder.UpgradeToDay31Async(app.Services);
await AssistantSeeder.UpgradeToDay32Async(app.Services);
await ContentSeeder.UpgradeToDay33Async(app.Services);
await ResearchSeeder.UpgradeToDay35Async(app.Services);
await ClientPackSeeder.UpgradeToDay37Async(app.Services);

app.Run();
