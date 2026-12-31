using System.Globalization;

namespace GrowthDesk.Crm.Api.ClientPacks;

/// Usd null: this costs something, and the price isn't known. How: the sum in words. Prices: the keys in the price book.
public sealed record CostLine(string What, decimal? Usd, string How, IReadOnlyList<string> Prices);
/// AtLeast: a line has no price, so the total is only what is known.
public sealed record Estimate(IReadOnlyList<CostLine> Lines, decimal Total, bool AtLeast);
/// What one AI message costs. Measured: the average of calls that this workspace has logged; otherwise the assumed figure.
public sealed record AiUnit(decimal Usd, int Measured);

/// Day 37: the monthly cost of each stack from the client's volumes. No database, no clock, no AI.
public static class CostRules
{
    public const string N8nOwn = "n8n-own", N8nCloud = "n8n-cloud", Zapier = "zapier", Make = "make", HighLevel = "gohighlevel", Own = "own";
    public static readonly string[] Stacks = [N8nOwn, N8nCloud, Zapier, Make, HighLevel, Own];
    public static readonly string[] Movers = [N8nOwn, N8nCloud, Zapier, Make];   // they move data and need a CRM beside them

    public const int MinMeasured = 5, FreeWaReplies = 1000;
    public const decimal AssumedAiUsd = 0.001m;   // above every call measured on Day 14 (about 760 tokens)
    private const decimal DbCu = 0.25m, DbHours = 730m, DbGb = 5m;

    public static string Name(string stack) => stack switch
    {
        N8nOwn => "n8n on an own server", N8nCloud => "n8n Cloud", Zapier => "Zapier", Make => "Make", HighLevel => "GoHighLevel", Own => "Own build, like GrowthDesk", _ => stack,
    };

    public static decimal Tasks(PackAnswers a) => a.Number("runs") * Math.Max(1, a.Number("steps"));
    public static decimal Credits(PackAnswers a) => a.Number("runs") * (Math.Max(1, a.Number("steps")) + 1);
    private static string N(decimal n) => n.ToString("#,0.####", CultureInfo.InvariantCulture);
    private static string Usd(string key) => PriceBook.Usd(key).ToString("0.####", CultureInfo.InvariantCulture);
    private static CostLine Flat(string what, string key, string how) => new(what, PriceBook.Usd(key), how, [key]);
    private static CostLine Unknown(string what, string how, params string[] prices) => new(what, null, how, prices);

    public static Estimate For(string stack, PackAnswers a, AiUnit ai)
    {
        var lines = new List<CostLine>();
        lines.AddRange(Platform(stack, a));
        if (Movers.Contains(stack) && a.Get("crm") is ("none" or "replace"))
            lines.Add(Unknown("A CRM beside it", "This stack doesn't bring one. Its price depends on which one is chosen."));
        lines.AddRange(Messages(stack, a));
        lines.AddRange(Ai(stack, a, ai));
        return new(lines, Math.Round(lines.Sum(l => l.Usd ?? 0), 2), lines.Any(l => l.Usd is null));
    }

    private static IEnumerable<CostLine> Platform(string stack, PackAnswers a)
    {
        var runs = a.Number("runs");
        switch (stack)
        {
            case N8nOwn:
                yield return Flat("Server for n8n", "render-2g", "The Community Edition is free and has no limit on runs. A server with 1 CPU and 2 GB; backups are extra.");
                break;
            case N8nCloud:
                yield return runs <= 2500 ? Flat("n8n Cloud, Starter", "n8n-starter", $"{N(runs)} runs of 2,500")
                    : runs <= 10000 ? Flat("n8n Cloud, Pro", "n8n-pro", $"{N(runs)} runs of 10,000")
                    : Unknown("n8n Cloud", $"{N(runs)} runs are more than Pro includes. Ask n8n.", "n8n-pro");
                break;
            case Zapier:
                var tasks = Tasks(a);
                yield return tasks <= 750 ? Flat("Zapier, Professional", "zapier-pro", $"{N(tasks)} tasks of 750: {N(runs)} runs × {N(Math.Max(1, a.Number("steps")))} actions")
                    : tasks <= 2000 ? Flat("Zapier, Team", "zapier-team", $"{N(tasks)} tasks of 2,000: {N(runs)} runs × {N(Math.Max(1, a.Number("steps")))} actions")
                    : Unknown("Zapier", $"{N(tasks)} tasks: {N(runs)} runs × {N(Math.Max(1, a.Number("steps")))} actions. Choose that many tasks on Zapier's price page.", "zapier-team");
                break;
            case Make:
                var credits = Credits(a);
                yield return credits <= 10000 ? Flat("Make, Core", "make-core", $"{N(credits)} credits of 10,000: {N(runs)} runs × {N(Math.Max(1, a.Number("steps")) + 1)} steps, the trigger included")
                    : Unknown("Make", $"{N(credits)} credits: {N(runs)} runs × {N(Math.Max(1, a.Number("steps")) + 1)} steps, the trigger included. Choose that many credits on Make's price page.", "make-core");
                break;
            case HighLevel:
                yield return Flat("GoHighLevel, Starter", "ghl-starter", "CRM, automations and calendar in one; contacts and users without a limit");
                break;
            case Own:
                yield return Flat("Server", "render-2g", "1 CPU and 2 GB for the services");
                yield return new("Database", Math.Round(DbCu * DbHours * PriceBook.Usd("neon-compute") + DbGb * PriceBook.Usd("neon-storage"), 2),
                    $"Always on at {N(DbCu)} CU for {N(DbHours)} hours × ${Usd("neon-compute")}, and {N(DbGb)} GB × ${Usd("neon-storage")}", ["neon-compute", "neon-storage"]);
                yield return Flat("Web hosting", "vercel-pro", "The free plan doesn't allow business use");
                break;
        }
    }

    private static IEnumerable<CostLine> Messages(string stack, PackAnswers a)
    {
        var (emails, sms, country) = (a.Number("emails"), a.Number("sms"), a.Get("country"));
        if (emails > 0)
            yield return stack == HighLevel ? new("Email", Math.Round(emails / 1000 * PriceBook.Usd("ghl-email"), 2), $"{N(emails)} emails × ${Usd("ghl-email")} for 1,000", ["ghl-email"])
                : emails <= 5000 ? Flat("Email, Brevo Starter", "brevo-starter", $"{N(emails)} emails of 5,000")
                : Unknown("Email, Brevo", $"{N(emails)} emails. Choose that many on Brevo's price page.", "brevo-starter");
        if (sms > 0) yield return PerMessage("Text messages", $"sms-{country}", sms, "messages of one part");

        var wa = a.Number("waTemplates") + a.Number("waMarketing") + a.Number("waReplies");
        if (stack == HighLevel && (wa > 0 || a.Needs("whatsapp"))) yield return Flat("WhatsApp add-on", "ghl-whatsapp", "On top of Meta's prices");
        if (a.Number("waTemplates") is > 0 and var templates) yield return PerMessage("WhatsApp reminders and confirmations", $"wa-{country}", templates, "messages");
        if (a.Number("waMarketing") is > 0 and var offers) yield return PerMessage("WhatsApp offers and newsletters", $"wa-{country}-marketing", offers, "messages");
        if (a.Number("waReplies") is > 0 and var replies)
            yield return replies <= FreeWaReplies ? new("WhatsApp replies", 0, $"{N(replies)} replies; the first 1,000 a month are free", [])
                : PerMessage("WhatsApp replies", $"wa-{country}", replies - FreeWaReplies, "replies after the free 1,000");
    }

    private static CostLine PerMessage(string what, string key, decimal count, string unit) => PriceBook.Find(key) is { } p
        ? new(what, Math.Round(count * p.Usd, 2), $"{N(count)} {unit} × ${Usd(key)}", [key])
        : Unknown(what, $"{N(count)} {unit}. The price for this country isn't in the price book.");

    private static IEnumerable<CostLine> Ai(string stack, PackAnswers a, AiUnit ai)
    {
        var (messages, minutes) = (a.Number("aiMessages"), a.Number("voiceMinutes"));
        if (stack == HighLevel)
        {
            if (messages <= 0 && minutes <= 0) yield break;
            yield return messages <= 1000 && minutes <= 100
                ? Flat("AI Employee, Growth", "ghl-ai-growth", $"{N(messages)} of 1,000 AI replies, {N(minutes)} of 100 call minutes")
                : Flat("AI Employee, Unlimited", "ghl-ai-unlimited", $"{N(messages)} AI replies and {N(minutes)} call minutes, under its fair-use rule");
            if (minutes > 0) yield return Unknown("Phone line for the AI's calls", "GoHighLevel charges it by the minute, on top.");
            yield break;
        }
        if (messages > 0)
            yield return new("AI for messages", Math.Round(messages * ai.Usd, 2), ai.Measured >= MinMeasured
                ? $"{N(messages)} messages × ${N(ai.Usd)}, the average of {ai.Measured} AI call summaries logged here" : $"{N(messages)} messages × ${N(ai.Usd)}, an assumed upper figure", []);
        if (minutes <= 0) yield break;
        yield return minutes <= 75 ? Flat("AI receptionist, ElevenLabs Starter", "voice-starter", $"{N(minutes)} of 75 minutes")
            : minutes <= 275 ? Flat("AI receptionist, ElevenLabs Creator", "voice-creator", $"{N(minutes)} of 275 minutes")
            : new("AI receptionist, ElevenLabs Creator", Math.Round(PriceBook.Usd("voice-creator") + (minutes - 275) * PriceBook.Usd("voice-minute"), 2),
                $"275 minutes for ${Usd("voice-creator")}, then {N(minutes - 275)} × ${Usd("voice-minute")}", ["voice-creator", "voice-minute"]);
        yield return Unknown("Phone line and language model for the AI's calls", "Charged by the minute, on top.");
    }
}
