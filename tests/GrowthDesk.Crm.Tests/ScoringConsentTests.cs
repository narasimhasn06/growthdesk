using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Consent;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 5 scoring, consent, texting hours and the outbox against the real database. Every test makes its own
/// people (random emails and phones) and puts back anything it changes, so re-runs pass on the same database.
[Collection(CrmCollection.Name)]
public sealed class ScoringConsentTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Cara = "cara@growthdesk.test",
        Vera = "viewer@growthdesk.test";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task Form_consent_is_recorded_with_its_source_and_the_new_lead_is_scored()
    {
        var (_, key) = await NewSource("harbourline", "WebForm");
        var res = await Hook("harbourline", key, new
        {
            firstName = "Consent", lastName = "Form", email = Email(), phone = Phone(), tags = new[] { "seller" },
            message = "Please value my house asap", consent = "yes", consent_text = "Keep me updated by email and text."
        });
        var result = (await Json(res)).GetProperty("results")[0];
        Assert.Equal("Hot", result.GetProperty("temperature").GetString());   // seller, valuation, asap, phone, new
        Assert.Contains("Consent recorded", result.GetProperty("reason").GetString());

        var view = await Json(AsAdmin, $"/api/crm/w/harbourline/contacts/{result.GetProperty("contactId").GetString()}/consent");
        var status = Channels(view);
        Assert.Equal("Granted", status["Email"]);
        Assert.Equal("Granted", status["Sms"]);
        Assert.Equal("Granted", status["WhatsApp"]);
        Assert.Equal("None", status["Call"]);                                  // calls need their own consent
        var email = view.GetProperty("channels").EnumerateArray().First(c => c.GetProperty("channel").GetString() == "Email");
        Assert.EndsWith(": consent box", email.GetProperty("source").GetString());
        Assert.Contains("Keep me updated", view.GetProperty("history")[0].GetProperty("evidence").GetString());

        var lead = await Json(AsAdmin, $"/api/crm/w/harbourline/leads/{result.GetProperty("leadId").GetString()}");
        Assert.StartsWith("Hot (", lead.GetProperty("lead").GetProperty("scoreReason").GetString());
    }

    [Fact]
    public async Task An_opt_out_on_one_channel_withdraws_every_channel_and_blocks_waiting_messages()
    {
        var id = await NewContact(AsAdmin, "harbourline");
        await Ok(AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/consent",
            new { channels = new[] { "Email", "Sms" }, source = "Verbal, on a call" }));
        var (night, _) = Zones();
        await Ok(AsAdmin.PutAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/time-zone", new { timeZone = night }));
        var sms = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/messages", new { channel = "Sms", body = "Hello" }));
        Assert.Equal("Deferred", sms.GetProperty("status").GetString());

        var view = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/opt-out",
            new { channel = "WhatsApp", source = "Replied STOP on WhatsApp" }));
        Assert.True(view.GetProperty("optedOut").GetBoolean());
        Assert.All(Channels(view).Values, s => Assert.Equal("Withdrawn", s));

        var messages = (await Json(AsAdmin, $"/api/crm/w/harbourline/contacts/{id}/messages")).EnumerateArray().ToList();
        var waited = messages.Single(m => m.GetProperty("id").GetString() == sms.GetProperty("id").GetString());
        Assert.Equal("Blocked", waited.GetProperty("status").GetString());
        var again = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/messages", new { channel = "Email", body = "Hi" }));
        Assert.Equal("Blocked", again.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Only_a_manager_can_record_consent_after_an_opt_out_and_only_with_evidence()
    {
        var ben = factory.As(Ben, "Agent");
        var id = await NewContact(ben, "harbourline");                         // Ben owns it, so he can see it
        await Ok(ben.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/consent", new { channels = new[] { "Email" }, source = "Website chat" }));
        await Ok(ben.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/opt-out", new { channel = "Email" }));

        var seat = await ben.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/consent", new { channels = new[] { "Email" }, source = "Asked again" });
        Assert.Equal(HttpStatusCode.Forbidden, seat.StatusCode);
        var viewer = await factory.As(Vera, "Viewer").PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/opt-out", new { channel = "Sms" });
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);

        var noEvidence = await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/consent", new { channels = new[] { "Email" }, source = "Asked again" });
        Assert.Equal(HttpStatusCode.BadRequest, noEvidence.StatusCode);
        var view = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{id}/consent",
            new { channels = new[] { "Email" }, source = "Asked again", evidence = "Email from them on 14 Dec asking to rejoin" }));
        Assert.False(view.GetProperty("optedOut").GetBoolean());
        var status = Channels(view);
        Assert.Equal("Granted", status["Email"]);
        Assert.Equal("Withdrawn", status["Sms"]);                              // other channels stay withdrawn
    }

    [Fact]
    public async Task Texts_wait_for_texting_hours_and_the_worker_sends_them_when_the_window_opens()
    {
        var id = await NewContact(AsAdmin, "northpaw");
        await Ok(AsAdmin.PostAsJsonAsync($"/api/crm/w/northpaw/contacts/{id}/consent", new { channels = new[] { "Sms" }, source = "Trade show sheet" }));
        var (night, day) = Zones();

        await Ok(AsAdmin.PutAsJsonAsync($"/api/crm/w/northpaw/contacts/{id}/time-zone", new { timeZone = day }));
        var now = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/northpaw/contacts/{id}/messages", new { channel = "Sms", body = "Day" }));
        Assert.Equal("Queued", now.GetProperty("status").GetString());

        await Ok(AsAdmin.PutAsJsonAsync($"/api/crm/w/northpaw/contacts/{id}/time-zone", new { timeZone = night }));
        var later = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/northpaw/contacts/{id}/messages", new { channel = "Sms", body = "Night" }));
        Assert.Equal("Deferred", later.GetProperty("status").GetString());
        var notBefore = later.GetProperty("notBefore").GetDateTime().ToUniversalTime();
        Assert.True(notBefore > DateTime.UtcNow);

        var processor = factory.Services.GetRequiredService<OutboxProcessor>();
        await processor.ProcessDueAsync(notBefore.AddMinutes(1), CancellationToken.None);
        var sent = (await Json(AsAdmin, $"/api/crm/w/northpaw/contacts/{id}/messages")).EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == later.GetProperty("id").GetString());
        Assert.Equal("Sent", sent.GetProperty("status").GetString());
        Assert.StartsWith("Dry run", sent.GetProperty("outcome").GetString());
        Assert.Equal(1, sent.GetProperty("attempts").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await AsAdmin.PutAsJsonAsync($"/api/crm/w/northpaw/contacts/{id}/time-zone", new { timeZone = "Mars/Olympus" })).StatusCode);
    }

    [Fact]
    public async Task The_keyword_hook_opts_out_by_phone_and_ignores_other_messages()
    {
        var (_, apiKey) = await NewSource("falcon", "Api");
        var (_, formKey) = await NewSource("falcon", "WebForm");
        var phone = "+44 " + Phone()[1..];
        var id = await NewContact(AsAdmin, "falcon", phone);
        await Ok(AsAdmin.PostAsJsonAsync($"/api/crm/w/falcon/contacts/{id}/consent", new { channels = new[] { "WhatsApp" }, source = "WhatsApp chat" }));

        var chat = await Json(await HookPath("falcon/opt-out", apiKey, new { phone, text = "Can we stop at 5?", channel = "WhatsApp" }));
        Assert.False(chat.GetProperty("matched").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await HookPath("falcon/opt-out", formKey, new { phone, text = "STOP" })).StatusCode);

        var stop = await Json(await HookPath("falcon/opt-out", apiKey, new { phone, text = "إيقاف", channel = "WhatsApp", messageId = "wamid.TEST" }));
        Assert.True(stop.GetProperty("optedOut").GetInt32() >= 1);
        var view = await Json(AsAdmin, $"/api/crm/w/falcon/contacts/{id}/consent");
        Assert.True(view.GetProperty("optedOut").GetBoolean());
        Assert.Equal("Withdrawn", Channels(view)["WhatsApp"]);
    }

    [Fact]
    public async Task Scoring_rules_are_manager_only_and_saving_them_rescores_open_leads()
    {
        var cara = factory.As(Cara, "Agent");
        Assert.Equal(HttpStatusCode.OK, (await cara.GetAsync("/api/crm/w/northpaw/scoring")).StatusCode);   // seats may read
        Assert.Equal(HttpStatusCode.Forbidden,
            (await cara.PutAsJsonAsync("/api/crm/w/northpaw/scoring", new { hotAt = 60, warmAt = 30, rules = Array.Empty<object>() })).StatusCode);

        var original = await Json(AsAdmin, "/api/crm/w/northpaw/scoring");
        try
        {
            var bad = await AsAdmin.PutAsJsonAsync("/api/crm/w/northpaw/scoring", new { hotAt = 30, warmAt = 30, rules = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

            var saved = await Json(await AsAdmin.PutAsJsonAsync("/api/crm/w/northpaw/scoring", new
            {
                hotAt = 60, warmAt = 30,
                rules = new[]
                {
                    new { kind = "HasTag", value = "Stockist", points = 50, label = "Stockist", active = true },
                    new { kind = "HasEmail", value = "", points = 20, label = "Email", active = true },
                }
            }));
            Assert.True(saved.GetProperty("rescored").GetInt32() > 0);
            Assert.Equal("stockist", saved.GetProperty("settings").GetProperty("rules")[0].GetProperty("value").GetString());

            var hot = (await Json(AsAdmin, "/api/crm/w/northpaw/leads?temperature=Hot")).EnumerateArray()
                .Select(l => l.GetProperty("title").GetString()).ToList();
            Assert.Contains("Paws & Co: launch range", hot);                 // stockist with an email: 70
        }
        finally
        {
            var rules = original.GetProperty("rules").EnumerateArray().Select(r => new
            {
                kind = r.GetProperty("kind").GetString(), value = r.GetProperty("value").GetString(),
                points = r.GetProperty("points").GetInt32(), label = r.GetProperty("label").GetString(),
                active = r.GetProperty("active").GetBoolean()
            }).ToArray();
            await Ok(AsAdmin.PutAsJsonAsync("/api/crm/w/northpaw/scoring",
                new { hotAt = original.GetProperty("hotAt").GetInt32(), warmAt = original.GetProperty("warmAt").GetInt32(), rules }));
        }
    }

    [Fact]
    public async Task The_lead_page_shows_which_rules_matched_and_viewers_cannot_rescore()
    {
        var (_, key) = await NewSource("harbourline", "Api");
        var result = (await Json(await Hook("harbourline", key, new { firstName = "Break", email = Email(), phone = Phone(), tags = "seller" })))
            .GetProperty("results")[0];
        var lead = result.GetProperty("leadId").GetString();
        var score = await Json(AsAdmin, $"/api/crm/w/harbourline/leads/{lead}/score");
        var labels = score.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("label").GetString()).ToList();
        Assert.Contains("Wants to sell", labels);
        Assert.Equal(score.GetProperty("score").GetInt32(), score.GetProperty("liveScore").GetInt32());

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsync($"/api/crm/w/harbourline/leads/{lead}/rescore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AsAdmin.PostAsync($"/api/crm/w/harbourline/leads/{lead}/rescore", null)).StatusCode);
    }

    [Fact]
    public async Task The_day5_upgrade_seeded_demo_consent_and_falcon_time_zones()
    {
        var sophie = await FindContact("harbourline", "Sophie");
        var view = await Json(AsAdmin, $"/api/crm/w/harbourline/contacts/{sophie}/consent");
        Assert.True(view.GetProperty("optedOut").GetBoolean());
        var optedOut = (await Json(AsAdmin, "/api/crm/w/harbourline/contacts?optedOut=true&pageSize=100")).GetProperty("items")
            .EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToList();
        Assert.Contains(sophie, optedOut);

        var omar = await FindContact("falcon", "Omar");
        var falcon = await Json(AsAdmin, $"/api/crm/w/falcon/contacts/{omar}/consent");
        Assert.Equal(("Asia/Dubai", "contact"), (falcon.GetProperty("timeZone").GetString(), falcon.GetProperty("zoneFrom").GetString()));
        Assert.Equal("Granted", Channels(falcon)["WhatsApp"]);

        var scoring = await Json(AsAdmin, "/api/crm/w/falcon/scoring");
        Assert.True(scoring.GetProperty("rules").GetArrayLength() > 0);
    }

    // ---- helpers ----

    private static readonly string[] Candidates =
    [
        "Pacific/Kiritimati", "Pacific/Auckland", "Asia/Tokyo", "Asia/Kolkata", "Asia/Dubai", "Europe/London",
        "America/New_York", "America/Los_Angeles", "Pacific/Honolulu", "Pacific/Pago_Pago",
    ];

    /// One zone where it is night now and one where it is day (08:00–20:00), each at least 15 minutes from the edges.
    private static (string Night, string Day) Zones()
    {
        string? night = null, day = null;
        foreach (var id in Candidates)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(id));
            var minutes = local.Hour * 60 + local.Minute;
            if (Math.Abs(minutes - 8 * 60) <= 15 || Math.Abs(minutes - 20 * 60) <= 15) continue;
            if (local.Hour is >= 8 and < 20) day ??= id;
            else night ??= id;
        }
        return (night ?? throw new InvalidOperationException("no night zone"), day ?? throw new InvalidOperationException("no day zone"));
    }

    private static Dictionary<string, string> Channels(JsonElement view) =>
        view.GetProperty("channels").EnumerateArray()
            .ToDictionary(c => c.GetProperty("channel").GetString()!, c => c.GetProperty("status").GetString()!);

    private async Task<string> NewContact(HttpClient client, string ws, string? phone = null)
    {
        var res = await client.PostAsJsonAsync($"/api/crm/w/{ws}/contacts",
            new { firstName = "Day5", lastName = "Test", email = Email(), phone = phone ?? "+44 " + Phone()[1..] });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task<string> FindContact(string ws, string search)
    {
        var items = (await Json(AsAdmin, $"/api/crm/w/{ws}/contacts?search={search}")).GetProperty("items");
        return items[0].GetProperty("id").GetString()!;
    }

    private async Task<(string Id, string Key)> NewSource(string ws, string kind)
    {
        var res = await AsAdmin.PostAsJsonAsync($"/api/crm/w/{ws}/intake/sources", new { kind, name = $"Day5 {kind} {Guid.NewGuid():N}"[..30] });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("source").GetProperty("id").GetString()!, body.GetProperty("key").GetString()!);
    }

    private Task<HttpResponseMessage> Hook(string ws, string key, object body) => HookPath(ws, key, body);

    private Task<HttpResponseMessage> HookPath(string path, string key, object body)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-GrowthDesk-Key", key);
        return client.PostAsJsonAsync($"/api/hooks/{path}", body);
    }

    private static async Task Ok(Task<HttpResponseMessage> call)
    {
        var res = await call;
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
    }

    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Email() => $"day5-{Guid.NewGuid():N}@example.com";

    /// A UK mobile in national format that no seed contact uses (the seed has 07700 900xxx).
    private static string Phone() => $"07700 9{Random.Shared.Next(10000, 90000)}";
}
