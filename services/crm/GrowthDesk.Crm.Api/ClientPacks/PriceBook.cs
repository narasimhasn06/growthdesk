namespace GrowthDesk.Crm.Api.ClientPacks;

/// A price as it stood on the page at Source on ReadOn. FirstHand: read on the provider's own site.
public sealed record Price(string Key, string Tool, string What, decimal Usd, string Unit, string Source, DateOnly ReadOn, bool FirstHand = true, string? Note = null);

/// Day 37: every price that the estimate uses, in US dollars and without tax. A price that isn't in here is shown as missing, never guessed.
/// To renew it: open each Source, correct Usd, and set the date. The page warns once the oldest price is over 90 days old.
public static class PriceBook
{
    public const int StaleAfterDays = 90;
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private const string N8n = "https://n8n.io/vs/mulesoft/", Zapier = "https://zapier.com/blog/what-is-a-task-in-zapier/", Make = "https://www.make.com/en/pricing",
        HighLevel = "https://www.gohighlevel.com/pricing", HighLevelAi = "https://help.gohighlevel.com/support/solutions/articles/155000006652-ai-product-pricing",
        HighLevelEmail = "https://help.gohighlevel.com/support/solutions/articles/155000001156-highlevel-pricing-guide", Render = "https://render.com/pricing",
        Neon = "https://neon.com/pricing", Vercel = "https://vercel.com/pricing", Brevo = "https://www.brevo.com/products/transactional-email/",
        Eleven = "https://elevenlabs.io/pricing/agents", WhatsApp = "https://www.chatmakky.com/blog/whatsapp-business-api-cost-by-country/",
        WhatsAppUs = "https://www.flowcall.co/blog/whatsapp-business-api-pricing";
    private const string MetaCard = "Meta publishes its prices as files; this is a report of them. Check Meta's own list before you quote it.";

    public static readonly IReadOnlyList<Price> All =
    [
        new("n8n-starter", "n8n Cloud", "Starter, 2,500 runs", 20m, "a month, paid yearly", N8n, Dec31),
        new("n8n-pro", "n8n Cloud", "Pro, 10,000 runs", 50m, "a month, paid yearly", N8n, Dec31),
        new("zapier-pro", "Zapier", "Professional, 750 tasks", 19.99m, "a month, paid yearly", Zapier, Dec31),
        new("zapier-team", "Zapier", "Team, 2,000 tasks", 69m, "a month, paid yearly", Zapier, Dec31),
        new("make-core", "Make", "Core, 10,000 credits", 12m, "a month", Make, Dec31),
        new("ghl-starter", "GoHighLevel", "Starter, up to 3 sub-accounts", 97m, "a month", HighLevel, Dec31),
        new("ghl-whatsapp", "GoHighLevel", "WhatsApp add-on", 10m, "a month", HighLevel, Dec31),
        new("ghl-ai-growth", "GoHighLevel", "AI Employee Growth, 1,000 AI replies and 100 call minutes", 50m, "a month", HighLevelAi, Dec31),
        new("ghl-ai-unlimited", "GoHighLevel", "AI Employee Unlimited, fair use", 97m, "a month", HighLevelAi, Dec31),
        new("ghl-email", "GoHighLevel", "Email", 0.675m, "for 1,000", HighLevelEmail, Dec31),
        new("render-2g", "Render", "Server with 1 CPU and 2 GB", 25m, "a month", Render, Dec31),
        new("neon-compute", "Neon", "Database, computing time (Launch)", 0.106m, "a CU-hour", Neon, Dec31),
        new("neon-storage", "Neon", "Database, storage (Launch)", 0.35m, "a GB and month", Neon, Dec31),
        new("vercel-pro", "Vercel", "Pro, one developer", 20m, "a month", Vercel, Dec31, Note: "The free plan is for non-commercial use only."),
        new("brevo-starter", "Brevo", "Starter, 5,000 emails", 9m, "a month", Brevo, Dec31, Note: "The free plan sends up to 300 a day."),
        new("voice-starter", "ElevenLabs", "Starter, 75 call minutes", 6m, "a month", Eleven, Dec31),
        new("voice-creator", "ElevenLabs", "Creator, 275 call minutes", 22m, "a month", Eleven, Dec31),
        new("voice-minute", "ElevenLabs", "Further call minutes", 0.08m, "a minute", Eleven, Dec31, Note: "The language model and the phone line are charged on top."),
        new("sms-GB", "Twilio", "Text message to the UK, mobile number", 0.056m, "for each part of 160 characters", "https://www.twilio.com/en-us/sms/pricing/gb", Dec31),
        new("sms-US", "Twilio", "Text message to the US", 0.0083m, "for each part of 160 characters", "https://www.twilio.com/en-us/pricing/messaging", Dec31, Note: "Carrier fees and the sender registration come on top."),
        new("wa-GB", "WhatsApp", "Reminder, confirmation or reply, UK", 0.022m, "a message", WhatsApp, Dec31, false, MetaCard),
        new("wa-GB-marketing", "WhatsApp", "Offer or newsletter, UK", 0.0635m, "a message", WhatsApp, Dec31, false, MetaCard),
        new("wa-AE", "WhatsApp", "Reminder, confirmation or reply, UAE", 0.0157m, "a message", WhatsApp, Dec31, false, MetaCard),
        new("wa-AE-marketing", "WhatsApp", "Offer or newsletter, UAE", 0.0576m, "a message", WhatsApp, Dec31, false, MetaCard),
        new("wa-IN", "WhatsApp", "Reminder, confirmation or reply, India, from 1 January 2027", 0.0012m, "a message", WhatsApp, Dec31, false, MetaCard),
        new("wa-IN-marketing", "WhatsApp", "Offer or newsletter, India, from 1 January 2027", 0.009m, "a message", WhatsApp, Dec31, false, MetaCard),
        new("wa-US", "WhatsApp", "Reminder, confirmation or reply, US", 0.0034m, "a message", WhatsAppUs, Dec31, false, MetaCard),
        new("wa-US-marketing", "WhatsApp", "Offer or newsletter, US", 0.025m, "a message", WhatsAppUs, Dec31, false, MetaCard),
    ];

    private static readonly Dictionary<string, Price> ByKey = All.ToDictionary(p => p.Key);
    public static Price? Find(string key) => ByKey.GetValueOrDefault(key);
    public static decimal Usd(string key) => ByKey[key].Usd;

    public static DateOnly Oldest => All.Min(p => p.ReadOn);
    public static bool IsStale(DateOnly today) => today.DayNumber - Oldest.DayNumber > StaleAfterDays;
}
