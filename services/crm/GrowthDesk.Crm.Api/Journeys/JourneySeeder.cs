using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Journeys;

/// Day 9 start-up step, once per workspace (JourneysSetUpAt): gives each demo workspace its journeys, switched on from
/// now (nothing that happened before enrols anyone), a review link, and gives Harbourline's past client a birthday today
/// so the birthday journey has someone to greet. A journey whose stage no longer exists (renamed) is skipped and logged.
public static class JourneySeeder
{
    private sealed record StepSeed(int Delay, JourneyAction Action, JourneyChannel Channel, string Body, string? Subject = null,
        string? Template = null, string? Language = null, string? Params = null);

    private sealed record JourneySeed(string Key, string Name, string Description, JourneyTrigger Trigger, string? Pipeline,
        string[] Stages, StepSeed[] Steps, string? Tag = null, bool StopOnReply = true);

    private static StepSeed Msg(int delay, JourneyChannel ch, string body, string? subject = null, string? template = null,
        string? language = null, string? prms = null) => new(delay, JourneyAction.Message, ch, body, subject, template, language, prms);

    private static StepSeed Team(int delay, string note) => new(delay, JourneyAction.NotifyTeam, JourneyChannel.Email, note);

    private const int Hour = 60, Day = 1440;

    private static readonly Dictionary<string, (string ReviewUrl, JourneySeed[] Journeys)> Seeds = new()
    {
        ["harbourline"] = ("https://example.com/harbourline/review", new JourneySeed[]
        {
            new("speed-to-lead", "Speed-to-lead", "Answers every new enquiry within a minute and tells the owner to call.",
                JourneyTrigger.LeadCreated, null, [],
            [
                Msg(0, JourneyChannel.Best,
                    "Hi {first_name}, thanks for contacting {workspace}. {owner} will call you shortly. Reply here with a good time to talk.",
                    "Thanks for your enquiry", "gd_speed_to_lead", "en_GB", "first_name,workspace"),
                Team(0, "New lead {lead_title}: please call {first_name} within 5 minutes."),
            ]),
            new("pre-valuation", "Pre-valuation", "Helps the seller prepare once a valuation is booked; the valuer gets a reminder.",
                JourneyTrigger.StageEntered, "Sales", ["Valuation booked"],
            [
                Msg(0, JourneyChannel.Email,
                    "Hi {first_name},\n\nThanks for booking your valuation with {workspace}. To get the most from it, have these ready: " +
                    "any recent improvements and their dates, the boiler and electrics certificates, and your service charge details " +
                    "if it is a flat.\n\n{owner} will confirm the time the day before.\n\nThe {workspace} team",
                    "Getting ready for your valuation"),
                Team(0, "Valuation booked for {first_name} ({lead_title}): prepare the comparables pack."),
            ]),
            new("post-valuation", "Post-valuation", "Follows up after the valuation until the property is listed or the seller replies.",
                JourneyTrigger.StageEntered, "Sales", ["Valuation done"],
            [
                Msg(2 * Hour, JourneyChannel.Best,
                    "Hi {first_name}, thank you for showing us around today. {owner} will email the valuation and our marketing plan shortly.",
                    template: "gd_post_valuation", language: "en_GB", prms: "first_name,owner"),
                Msg(3 * Day, JourneyChannel.Email,
                    "Hi {first_name},\n\nDo you have any questions about the valuation? Happy to talk through the price, the fees or " +
                    "the photos and floorplan.\n\n{owner}, {workspace}", "Any questions about your valuation?"),
                Msg(7 * Day, JourneyChannel.Best,
                    "Hi {first_name}, just checking in. If you are ready to go to market, reply YES and {owner} will send the agreement."),
            ]),
            new("review-request", "Review request", "Asks for a review three days after a sale completes.",
                JourneyTrigger.StageEntered, "Sales", ["Completed"],
            [
                Msg(3 * Day, JourneyChannel.Best,
                    "Hi {first_name}, congratulations again on completing! If we helped, would you leave us a short review? {review_link}"),
            ]),
            new("birthday", "Past-client birthday", "Sends past clients a birthday message.",
                JourneyTrigger.Birthday, null, [],
            [
                Msg(0, JourneyChannel.Best, "Happy birthday, {first_name}! Best wishes from everyone at {workspace}."),
            ], Tag: "past-client", StopOnReply: false),
        }),

        ["northpaw"] = ("https://example.com/northpaw/review", new JourneySeed[]
        {
            new("speed-to-lead", "Speed-to-lead", "Thanks every new stockist lead straight away.",
                JourneyTrigger.LeadCreated, null, [],
            [
                Msg(0, JourneyChannel.Best,
                    "Hi {first_name}, thanks for your interest in stocking {workspace}! {owner} will be in touch today about samples.",
                    "Thanks for your stockist enquiry"),
                Team(0, "New stockist lead {lead_title}: reply to {first_name} today."),
            ]),
            new("samples-follow-up", "Samples follow-up", "Checks in after samples go out, until a trial order arrives.",
                JourneyTrigger.StageEntered, "Wholesale", ["Samples sent"],
            [
                Msg(4 * Day, JourneyChannel.Email,
                    "Hi {first_name},\n\nYour samples should have arrived by now. How did the pups like them? If you'd like a trial " +
                    "order, reply with the flavors and we'll set it up.\n\n{owner}, {workspace}", "How did the samples go?"),
            ]),
        }),

        ["falcon"] = ("https://example.com/falcon/review", new JourneySeed[]
        {
            new("speed-to-lead", "Speed-to-lead", "Welcomes every new enquiry in Arabic and English within a minute.",
                JourneyTrigger.LeadCreated, null, [],
            [
                Msg(0, JourneyChannel.Best,
                    "مرحباً {first_name}، شكراً لتواصلك مع {workspace}. سيتصل بك فريقنا قريباً.\nHi {first_name}, thanks for contacting {workspace}. Our team will call you soon.",
                    "Thanks for contacting us", "gd_speed_to_lead", "en_GB", "first_name,workspace"),
            ]),
            new("trial-reminder", "Trial session reminder", "Reminds parents what to bring once a trial session is booked.",
                JourneyTrigger.StageEntered, "Registrations", ["Trial session booked"],
            [
                Msg(0, JourneyChannel.Best,
                    "Hi {first_name}, your trial session at {workspace} is booked. Please bring sports shoes, a water bottle and arrive 10 minutes early."),
            ]),
            new("renewal-reminder", "Renewal reminder", "Reminds families that a term is due for renewal.",
                JourneyTrigger.StageEntered, "Renewals", ["Due in 30 days"],
            [
                Msg(0, JourneyChannel.Email,
                    "Dear {first_name},\n\nThe current term ends in 30 days. Renew now to keep your child's place in the group.\n\n{workspace}",
                    "Time to renew"),
                Msg(7 * Day, JourneyChannel.Best, "Hi {first_name}, a reminder that the term ends soon. Reply RENEW and the front desk will help."),
            ]),
        }),
    };

    public static async Task UpgradeToDay9Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking()
                .Where(w => w.JourneysSetUpAt == null).Select(w => w.Id).ToListAsync();

        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(JourneySeeder));
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

            var made = 0;
            var skipped = new List<string>();
            if (Seeds.TryGetValue(ws.Slug, out var seed))
            {
                if (ws.ReviewUrl.Length == 0) ws.ReviewUrl = seed.ReviewUrl;
                var pipelines = await db.Pipelines.Include(p => p.Stages).ToListAsync();
                foreach (var j in seed.Journeys)
                {
                    if (await db.Journeys.AnyAsync(x => x.Key == j.Key)) continue;
                    Guid? stageId = null;
                    if (j.Trigger == JourneyTrigger.StageEntered)
                    {
                        stageId = pipelines.Where(p => p.Name.Equals(j.Pipeline, StringComparison.OrdinalIgnoreCase))
                            .SelectMany(p => p.Stages)
                            .FirstOrDefault(s => j.Stages.Any(n => n.Equals(s.Name, StringComparison.OrdinalIgnoreCase)))?.Id;
                        if (stageId is null)
                        {
                            skipped.Add($"{j.Name} (no stage {string.Join("/", j.Stages)} in {j.Pipeline})");
                            continue;
                        }
                    }
                    var journey = new Journey
                    {
                        Key = j.Key, Name = j.Name, Description = j.Description, Trigger = j.Trigger, StageId = stageId,
                        TagFilter = j.Tag, StopOnReply = j.StopOnReply, StopOnStageChange = true, SkipImported = true,
                        Active = true, ActiveSince = now, CreatedAt = now, UpdatedAt = now,
                    };
                    for (var i = 0; i < j.Steps.Length; i++)
                    {
                        var s = j.Steps[i];
                        journey.Steps.Add(new JourneyStep
                        {
                            JourneyId = journey.Id, Position = i, DelayMinutes = s.Delay, Action = s.Action, Channel = s.Channel,
                            Subject = s.Subject, Body = s.Body, WhatsAppTemplate = s.Template, TemplateLanguage = s.Language,
                            TemplateParams = s.Params,
                        });
                    }
                    db.Journeys.Add(journey);
                    made++;
                }

                // A past client with a birthday today, in the workspace's calendar, for the birthday journey.
                if (ws.Slug == "harbourline")
                {
                    var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, ContactZones.FindOrUtc(ws.TimeZone)));
                    var emily = await db.Contacts.FirstOrDefaultAsync(c => c.Email == "emily.turner@example.org" && c.Birthday == null);
                    if (emily is not null)
                    {
                        emily.Birthday = new DateOnly(1985, today.Month, today.Month == 2 && today.Day == 29 ? 28 : today.Day);
                        if (!emily.Tags.Contains("past-client")) emily.Tags = [.. emily.Tags, "past-client"];
                    }
                }
            }
            ws.JourneysSetUpAt = now;
            await db.SaveChangesAsync();
            log.LogInformation("Day 9 upgrade of {Workspace}: {Made} journeys switched on{Skipped}",
                ws.Slug, made, skipped.Count > 0 ? "; skipped " + string.Join(", ", skipped) : "");
        }
    }
}
