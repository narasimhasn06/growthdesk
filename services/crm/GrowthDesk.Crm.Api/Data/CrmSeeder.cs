using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Crm.Api.Scoring;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Data;

/// Seeds the three fictional workspaces with members, pipelines, contacts and leads.
/// Runs only when Seed:DemoData is "true". A workspace that already exists is left alone, so it is safe
/// on every start and never overwrites changes made in the app. Every name, email and phone is invented:
/// emails use example.com/.org/.net, UK phones use Ofcom's drama range (07700 900xxx), US phones 555-01xx.
/// Falcon's families are expats with UK mobiles, so their numbers carry +44. Phones are stored as E.164.
public static class CrmSeeder
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Cara = "cara@growthdesk.test",
        Vera = "viewer@growthdesk.test", Demo = "demo@growthdesk.test";

    private sealed record StageSeed(string Name, StageKind Kind = StageKind.Open);
    private sealed record PipelineSeed(string Name, StageSeed[] Stages);
    private sealed record ContactSeed(string First, string Last, string? Email, string? Phone, string? Company, string Source, string[] Tags);
    // Contact is an index into the contact list; Stage is a stage name in the pipeline; Seat is a member email or null.
    private sealed record LeadSeed(int Contact, string Pipeline, string Stage, string Title, decimal? Value, string? Seat, int DaysAgo);
    private sealed record WorkspaceSeed(string Slug, string Name, string Industry, string TimeZone, string Currency, string Country,
        (string Email, string Name, MemberRole Role)[] Members, PipelineSeed[] Pipelines, ContactSeed[] Contacts, LeadSeed[] Leads);

    public static async Task RunAsync(IServiceProvider services, IConfiguration config)
    {
        if (!string.Equals(config["Seed:DemoData"], "true", StringComparison.OrdinalIgnoreCase)) return;

        foreach (var seed in Workspaces)
        {
            using var scope = services.CreateScope();   // fresh DbContext and access per workspace
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var access = scope.ServiceProvider.GetRequiredService<WorkspaceAccess>();
            var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            if (await db.Workspaces.AnyAsync(w => w.Slug == seed.Slug)) continue;
            await SeedAsync(db, access, clock.GetUtcNow().UtcDateTime, seed);
        }
    }

    private static readonly Dictionary<string, string> DemoCountry = new() { ["harbourline"] = "GB", ["northpaw"] = "US", ["falcon"] = "AE" };

    /// Day 4, once for each workspace made before it (its DefaultCountry is still empty): set the country
    /// (the demo workspaces by name, others from their time zone), turn on round robin for the demo workspaces,
    /// and rewrite stored phones as E.164 so de-duplication can match them. A phone that can't be read is
    /// left as typed and counted in the log. Safe on every start: it only touches workspaces with no country.
    public static async Task UpgradeToDay4Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking()
                .Where(w => w.DefaultCountry == "").Select(w => w.Id).ToListAsync();

        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var access = scope.ServiceProvider.GetRequiredService<WorkspaceAccess>();
            var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CrmSeeder));
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            access.Set(ws, null, MemberRole.Manager);

            ws.DefaultCountry = DemoCountry.GetValueOrDefault(ws.Slug) ?? PhoneNumbers.CountryForTimeZone(ws.TimeZone);
            if (DemoCountry.ContainsKey(ws.Slug)) ws.RoutingMode = RoutingMode.RoundRobin;

            int changed = 0, unread = 0;
            foreach (var c in await db.Contacts.Where(c => c.Phone != null).ToListAsync())
            {
                // The Day 3 seed gave Falcon's families UK drama-range numbers typed the UK way, hence GB second.
                var e164 = PhoneNumbers.Normalize(c.Phone, ws.DefaultCountry) ?? PhoneNumbers.Normalize(c.Phone, "GB");
                if (e164 is null) { unread++; continue; }
                if (e164 == c.Phone) continue;
                c.Phone = e164;
                changed++;
            }
            await db.SaveChangesAsync();
            log.LogInformation("Day 4 upgrade of {Workspace}: country {Country}, routing {Routing}, {Changed} phones to E.164, {Unread} left as typed",
                ws.Slug, ws.DefaultCountry, ws.RoutingMode, changed, unread);
        }
    }

    /// Day 5, once for each workspace (its ScoringSetUpAt is still empty): starting scoring rules, the demo
    /// consent history (grants with their source, and one opt-out per workspace), Falcon's families set to
    /// Dubai's time zone (they live there but keep UK mobiles), then a first score for every open lead.
    /// Safe on every start: a workspace that already has a ScoringSetUpAt is skipped.
    public static async Task UpgradeToDay5Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking()
                .Where(w => w.ScoringSetUpAt == null).Select(w => w.Id).ToListAsync();

        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var access = sp.GetRequiredService<WorkspaceAccess>();
            var consent = sp.GetRequiredService<ConsentService>();
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CrmSeeder));
            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            access.Set(ws, null, MemberRole.Manager);

            var rules = 0;
            if (!await db.ScoringRules.AnyAsync())
            {
                var defaults = DefaultRules.For(ws.Slug);
                db.ScoringRules.AddRange(defaults);
                rules = defaults.Count;
            }

            int people = 0, optOuts = 0, zones = 0;
            if (DemoConsent.TryGetValue(ws.Slug, out var seeds) && !await db.Consents.AnyAsync())
            {
                var emails = seeds.Select(s => s.Email).ToList();
                var contacts = await db.Contacts.Where(c => c.Email != null && emails.Contains(c.Email)).ToListAsync();
                foreach (var s in seeds)
                {
                    var c = contacts.FirstOrDefault(x => x.Email == s.Email);
                    if (c is null) continue;
                    var at = now.AddDays(-s.DaysAgo);
                    consent.Grant(c, s.Channels, s.Source, s.Evidence, "Demo seed", at);
                    people++;
                    if (s.OptOutOn is { } on)
                    {
                        consent.OptOut(c, on, s.OptOutSource!, null, "Demo seed", at.AddDays(s.OptOutAfterDays));
                        optOuts++;
                    }
                }
            }
            if (ws.Slug == "falcon")
                foreach (var c in await db.Contacts.Where(c => c.TimeZone == null && c.Phone != null && c.Phone.StartsWith("+44")).ToListAsync())
                {
                    c.TimeZone = "Asia/Dubai";
                    zones++;
                }

            ws.ScoringSetUpAt = now;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var scored = await sp.GetRequiredService<ScoringService>().RescoreOpenAsync(CancellationToken.None);
            log.LogInformation("Day 5 upgrade of {Workspace}: {Rules} scoring rules, consent for {People} people ({OptOuts} opted out), {Zones} time zones set, {Scored} open leads scored",
                ws.Slug, rules, people, optOuts, zones, scored);
        }
    }

    private sealed record ConsentSeed(string Email, ConsentChannel[] Channels, string Source, string Evidence, int DaysAgo,
        ConsentChannel? OptOutOn = null, string? OptOutSource = null, int OptOutAfterDays = 0);

    private const string BoxText = "Ticked: \"Keep me updated about my enquiry by email and text. Reply STOP to opt out.\"";

    // Invented consent history for the demo contacts above, matched by email.
    private static readonly Dictionary<string, ConsentSeed[]> DemoConsent = new()
    {
        ["harbourline"] =
        [
            new("olivia.grant@example.com", [ConsentChannel.Email, ConsentChannel.Sms], "Homepage form consent box", BoxText, 38),
            new("priya.shah@example.org", [ConsentChannel.Email, ConsentChannel.Sms, ConsentChannel.WhatsApp], "Meta lead ad consent question",
                "Answered yes to \"May we contact you by email, text or WhatsApp?\"", 30),
            new("aisha.rahman@example.org", [ConsentChannel.Email, ConsentChannel.Sms], "Valuation quiz consent box", BoxText, 3),
            new("sophie.b@example.net", [ConsentChannel.Email, ConsentChannel.Sms], "Homepage form consent box", BoxText, 34,
                ConsentChannel.Sms, "Replied STOP by SMS", 20),
            new("hannah.cole@example.net", [ConsentChannel.Email], "Mortgage enquiry form", "Ticked: \"Email me about my mortgage enquiry.\"", 25),
            new("emily.turner@example.org", [ConsentChannel.Email, ConsentChannel.Sms, ConsentChannel.Call], "Past client: signed form at completion",
                "Paper consent form scanned to the client file", 39),
        ],
        ["northpaw"] =
        [
            new("jenna@pawsandco.example.com", [ConsentChannel.Email], "Wholesale enquiry form", "Ticked: \"Send me wholesale news and offers.\"", 33),
            new("kevin.park@example.net", [ConsentChannel.Email, ConsentChannel.Sms], "Trade show sign-up sheet", "Signed sheet, Pet Expo stand 14", 30),
            new("megan.doyle@example.net", [ConsentChannel.Email], "Shopify checkout opt-in", "Checked \"Email me with news and offers\" at checkout", 36,
                ConsentChannel.Email, "Unsubscribe link in newsletter", 10),
            new("luis.h@example.com", [ConsentChannel.Email, ConsentChannel.Sms], "Referral call, verbal", "Agreed on a call with Cara", 20),
        ],
        ["falcon"] =
        [
            new("omar.alfarsi@example.com", [ConsentChannel.WhatsApp, ConsentChannel.Sms], "WhatsApp chat: said yes to updates",
                "Answered \"نعم\" (yes) to \"May we send you class updates?\"", 20),
            new("layla.haddad@example.org", [ConsentChannel.WhatsApp], "WhatsApp chat: said yes to updates", "Answered yes to \"May we send you class updates?\"", 5),
            new("james.carter@example.net", [ConsentChannel.Email, ConsentChannel.WhatsApp], "Website form consent box", BoxText, 15),
            new("yousef.nasser@example.net", [ConsentChannel.WhatsApp], "WhatsApp chat: said yes to updates", "Answered yes to \"May we send you class updates?\"", 30,
                ConsentChannel.WhatsApp, "Replied إيقاف (stop) on WhatsApp", 25),
            new("grace.lim@example.com", [ConsentChannel.Email, ConsentChannel.Sms], "Paper form at the front desk", "Signed registration form, page 2", 10),
        ],
    };

    private static async Task SeedAsync(CrmDb db, WorkspaceAccess access, DateTime now, WorkspaceSeed seed)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var ws = new Workspace
        {
            Slug = seed.Slug, Name = seed.Name, Industry = seed.Industry, TimeZone = seed.TimeZone,
            Currency = seed.Currency, DefaultCountry = seed.Country, RoutingMode = RoutingMode.RoundRobin, CreatedAt = now
        };
        db.Workspaces.Add(ws);
        await db.SaveChangesAsync();
        access.Set(ws, null, MemberRole.Manager);   // from here on, the tenant guard checks every row

        var members = seed.Members.ToDictionary(m => m.Email,
            m => new WorkspaceMember { Email = m.Email, DisplayName = m.Name, Role = m.Role, AddedAt = now });
        db.Members.AddRange(members.Values);

        var stages = new Dictionary<(string, string), Stage>();
        var pipelines = new Dictionary<string, Pipeline>();
        for (var i = 0; i < seed.Pipelines.Length; i++)
        {
            var ps = seed.Pipelines[i];
            var p = new Pipeline { Name = ps.Name, Position = i, IsDefault = i == 0 };
            for (var j = 0; j < ps.Stages.Length; j++)
            {
                var s = new Stage { PipelineId = p.Id, Name = ps.Stages[j].Name, Kind = ps.Stages[j].Kind, Position = j };
                p.Stages.Add(s);
                stages[(ps.Name, s.Name)] = s;
            }
            pipelines[ps.Name] = p;
            db.Pipelines.Add(p);
        }

        var contacts = seed.Contacts.Select((c, i) => new Contact
        {
            FirstName = c.First, LastName = c.Last, Email = c.Email, Phone = PhoneNumbers.Normalize(c.Phone, seed.Country) ?? c.Phone,
            Company = c.Company,
            Source = c.Source, Tags = [.. c.Tags], CreatedAt = now.AddDays(-40 + i), UpdatedAt = now.AddDays(-40 + i)
        }).ToList();
        db.Contacts.AddRange(contacts);

        foreach (var l in seed.Leads)
        {
            var stage = stages[(l.Pipeline, l.Stage)];
            var first = pipelines[l.Pipeline].Stages.MinBy(s => s.Position)!;
            var created = now.AddDays(-l.DaysAgo - 3);
            var moved = now.AddDays(-l.DaysAgo);
            var lead = new Lead
            {
                ContactId = contacts[l.Contact].Id, PipelineId = pipelines[l.Pipeline].Id, StageId = stage.Id,
                Title = l.Title, Value = l.Value, Source = contacts[l.Contact].Source,
                AssignedMemberId = l.Seat is null ? null : members[l.Seat].Id,
                CreatedAt = created, UpdatedAt = moved, StageChangedAt = moved
            };
            db.Leads.Add(lead);
            db.StageChanges.Add(new LeadStageChange { LeadId = lead.Id, ToStageId = first.Id, At = created, By = "Demo seed" });
            if (stage != first)
                db.StageChanges.Add(new LeadStageChange { LeadId = lead.Id, FromStageId = first.Id, ToStageId = stage.Id, At = moved, By = "Demo seed" });
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    private static readonly (string, string, MemberRole)[] Everyone =
    [
        (Admin, "Ava Admin", MemberRole.Manager), (Vera, "Vera Viewer", MemberRole.Viewer), (Demo, "Demo Visitor", MemberRole.Viewer)
    ];

    private static readonly WorkspaceSeed[] Workspaces =
    [
        new("harbourline", "Harbourline Estates", "Property sales, lettings and mortgages", "Europe/London", "GBP", "GB",
            [.. Everyone, (Ben, "Ben Agent", MemberRole.Seat), (Cara, "Cara Seat", MemberRole.Seat)],
            [
                new("Sales", [new("New enquiry"), new("Valuation booked"), new("Valuation done"), new("Listed"),
                    new("Offer received"), new("Sold STC"), new("Completed", StageKind.Won), new("Lost", StageKind.Lost)]),
                new("Lettings", [new("Enquiry"), new("Viewing booked"), new("Application"), new("Referencing"),
                    new("Let agreed", StageKind.Won), new("Lost", StageKind.Lost)]),
                new("Mortgages", [new("Enquiry"), new("Fact find"), new("Decision in principle"), new("Application submitted"),
                    new("Offer issued", StageKind.Won), new("Lost", StageKind.Lost)]),
            ],
            [
                new("Olivia", "Grant", "olivia.grant@example.com", "07700 900101", null, "Website form", ["seller"]),
                new("Thomas", "Reid", "t.reid@example.net", "07700 900102", null, "Zillow", ["seller", "chain-free"]),
                new("Priya", "Shah", "priya.shah@example.org", "07700 900103", null, "Meta lead ad", ["buyer", "first-time-buyer"]),
                new("Daniel", "Okafor", "d.okafor@example.com", "07700 900104", null, "Referral", ["landlord"]),
                new("Sophie", "Bennett", "sophie.b@example.net", "07700 900105", null, "Website form", ["tenant"]),
                new("Marcus", "Hale", "marcus.hale@example.com", "07700 900106", "Hale Lettings", "Phone", ["landlord", "portfolio"]),
                new("Aisha", "Rahman", "aisha.rahman@example.org", "07700 900107", null, "Valuation quiz", ["seller"]),
                new("George", "Whitfield", "g.whitfield@example.com", "07700 900108", null, "Meta lead ad", ["buyer"]),
                new("Hannah", "Cole", "hannah.cole@example.net", "07700 900109", null, "Website form", ["mortgage"]),
                new("Leo", "Martins", "leo.martins@example.com", "07700 900110", null, "Zillow", ["buyer", "mortgage"]),
                new("Emily", "Turner", "emily.turner@example.org", "07700 900111", null, "Past client", ["past-client"]),
                new("Ravi", "Patel", "ravi.patel@example.com", "07700 900112", "Patel & Co", "Referral", ["investor"]),
            ],
            [
                new(0, "Sales", "Valuation booked", "Sell 3-bed semi, Kingsbridge Road", 425_000, Ben, 2),
                new(1, "Sales", "Listed", "Sell 2-bed flat, Quayside", 310_000, Cara, 6),
                new(6, "Sales", "New enquiry", "Valuation request, 4-bed detached", 640_000, null, 0),
                new(11, "Sales", "Offer received", "Sell buy-to-let terrace, Mill Lane", 285_000, Ben, 4),
                new(10, "Sales", "Completed", "Sold 3-bed townhouse, Orchard Close", 390_000, Cara, 9),
                new(2, "Sales", "New enquiry", "Buyer: 2-bed under £300k", null, Cara, 1),
                new(7, "Sales", "Lost", "Buyer: family home near schools", null, Ben, 12),
                new(3, "Lettings", "Viewing booked", "Let 1-bed flat, Harbour View", 1_250, Ben, 3),
                new(5, "Lettings", "Referencing", "Let 3 units, Hale portfolio", 3_600, Cara, 5),
                new(4, "Lettings", "Enquiry", "Tenant: 2-bed near station", null, null, 0),
                new(8, "Mortgages", "Fact find", "Remortgage, fixed rate ending", 220_000, Ben, 2),
                new(9, "Mortgages", "Decision in principle", "First mortgage, £280k purchase", 252_000, Cara, 7),
                new(2, "Mortgages", "Enquiry", "First-time buyer mortgage", 240_000, null, 1),
                new(11, "Mortgages", "Offer issued", "Buy-to-let mortgage, Mill Lane", 190_000, Ben, 15),
            ]),

        new("northpaw", "Northpaw Treats", "Pet-treat brand on a Shopify development store", "America/New_York", "USD", "US",
            [.. Everyone, (Cara, "Cara Seat", MemberRole.Seat)],
            [
                new("Wholesale", [new("New stockist lead"), new("Samples sent"), new("Trial order"),
                    new("Regular stockist", StageKind.Won), new("Lost", StageKind.Lost)]),
            ],
            [
                new("Jenna", "Morales", "jenna@pawsandco.example.com", "+1 202 555 0141", "Paws & Co Boutique", "Website form", ["stockist", "boutique"]),
                new("Kevin", "Park", "kevin.park@example.net", "+1 202 555 0142", "Park Vet Clinic", "Trade show", ["stockist", "vet"]),
                new("Rachel", "Owens", "rachel@groomroom.example.org", "+1 202 555 0143", "The Groom Room", "Instagram", ["stockist", "groomer"]),
                new("Luis", "Hernandez", "luis.h@example.com", "+1 202 555 0144", "Barkside Market", "Referral", ["stockist"]),
                new("Megan", "Doyle", "megan.doyle@example.net", "+1 202 555 0145", null, "Shopify order", ["customer", "repeat"]),
                new("Sam", "Whitaker", "sam@dogdaycafe.example.com", "+1 202 555 0146", "Dog Day Cafe", "Cold outreach", ["stockist", "cafe"]),
            ],
            [
                new(0, "Wholesale", "Samples sent", "Paws & Co: launch range", 1_800, Cara, 3),
                new(1, "Wholesale", "Trial order", "Park Vet: dental chews", 950, Cara, 6),
                new(2, "Wholesale", "New stockist lead", "Groom Room: counter display", 600, null, 1),
                new(3, "Wholesale", "Regular stockist", "Barkside: monthly order", 2_400, Cara, 10),
                new(5, "Wholesale", "Lost", "Dog Day Cafe: treat jars", 400, null, 14),
                new(5, "Wholesale", "New stockist lead", "Dog Day Cafe: second try", 400, null, 0),
            ]),

        new("falcon", "Falcon Sports Academy", "Sports training academy (Arabic and English)", "Asia/Dubai", "AED", "AE",
            [.. Everyone, (Ben, "Ben Agent", MemberRole.Seat)],
            [
                new("Registrations", [new("Enquiry"), new("Trial session booked"), new("Trial attended"),
                    new("Registered", StageKind.Won), new("Lost", StageKind.Lost)]),
                new("Renewals", [new("Due in 30 days"), new("Reminder sent"), new("Renewed", StageKind.Won), new("Lapsed", StageKind.Lost)]),
            ],
            [
                new("Omar", "Al-Farsi", "omar.alfarsi@example.com", "+44 7700 900201", null, "WhatsApp", ["parent", "arabic"]),
                new("Layla", "Haddad", "layla.haddad@example.org", "+44 7700 900202", null, "WhatsApp", ["parent", "arabic"]),
                new("James", "Carter", "james.carter@example.net", "+44 7700 900203", null, "Website form", ["parent", "english"]),
                new("Noor", "Saleh", "noor.saleh@example.com", "+44 7700 900204", null, "Instagram", ["parent", "arabic"]),
                new("Fatima", "Zahra", "fatima.z@example.org", "+44 7700 900205", null, "Referral", ["parent", "arabic"]),
                new("Ethan", "Brooks", "ethan.brooks@example.com", "+44 7700 900206", null, "Website form", ["adult", "english"]),
                new("Yousef", "Nasser", "yousef.nasser@example.net", "+44 7700 900207", null, "WhatsApp", ["parent", "arabic"]),
                new("Grace", "Lim", "grace.lim@example.com", "+44 7700 900208", null, "Walk-in", ["parent", "english"]),
            ],
            [
                new(0, "Registrations", "Trial session booked", "Football U10 — Omar's son", 1_200, Ben, 1),
                new(1, "Registrations", "Enquiry", "Swimming U8 — Layla's daughter", 950, null, 0),
                new(2, "Registrations", "Trial attended", "Tennis U12", 1_400, Ben, 4),
                new(3, "Registrations", "Registered", "Football U14", 1_200, Ben, 8),
                new(5, "Registrations", "Lost", "Adult fitness bootcamp", 800, null, 11),
                new(4, "Renewals", "Due in 30 days", "Term 3 renewal — gymnastics", 1_100, Ben, 2),
                new(6, "Renewals", "Reminder sent", "Term 3 renewal — football", 1_200, Ben, 5),
                new(7, "Renewals", "Renewed", "Term 3 renewal — swimming", 950, null, 6),
                new(6, "Renewals", "Due in 30 days", "Term 3 renewal — sibling discount", 1_000, null, 1),
            ]),
    ];
}
