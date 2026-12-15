using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Journeys;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 9 journeys and the dashboard against the real database. The journey worker is off in tests
/// (Journeys__PollSeconds=0); each test runs a pass itself, through the API or the engine with a pinned clock.
/// Every test makes its own people, so re-runs pass on the same database.
[Collection(CrmCollection.Name)]
public sealed class JourneyTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task A_new_form_lead_gets_the_speed_to_lead_message_within_one_pass_and_shows_on_the_dashboard()
    {
        var source = await NewSource();
        var hook = factory.CreateClient();
        hook.DefaultRequestHeaders.Add("X-GrowthDesk-Key", source);
        var result = (await Json(await hook.PostAsJsonAsync("/api/hooks/harbourline", new
        {
            firstName = "Speedy", lastName = "Day9", email = Email(), phone = Phone(), message = "Please value my flat", consent = "yes"
        }))).GetProperty("results")[0];
        var contactId = result.GetProperty("contactId").GetString();

        var run = await Json(await AsAdmin.PostAsync($"{Ws}/journeys/run", null));
        Assert.True(run.GetProperty("enrolled").GetInt32() >= 1);

        var journeys = await Json(AsAdmin, $"{Ws}/contacts/{contactId}/journeys");
        var speed = journeys.EnumerateArray().Single(j => j.GetProperty("journey").GetString() == "Speed-to-lead");
        Assert.Equal("Completed", speed.GetProperty("status").GetString());   // message, then "tell the team" (skipped: no n8n)

        var events = (await Json(AsAdmin, $"{Ws}/journeys/events")).EnumerateArray()
            .Where(e => e.GetProperty("contactId").GetString() == contactId).ToList();
        var message = events.Single(e => e.GetProperty("step").GetInt32() == 1);
        Assert.Contains(message.GetProperty("outcome").GetString(), new[] { "Queued", "Deferred" });   // Deferred at night in London
        Assert.StartsWith("WhatsApp:", message.GetProperty("detail").GetString());                     // they ticked the consent box
        Assert.Equal("Skipped", events.Single(e => e.GetProperty("step").GetInt32() == 2).GetProperty("outcome").GetString());

        var thread = await Json(AsAdmin, $"{Ws}/contacts/{contactId}/conversation");
        Assert.NotEqual(JsonValueKind.Null, thread.GetProperty("conversationId").ValueKind);

        var dash = await Json(AsAdmin, $"{Ws}/dashboard?days=7");
        Assert.True(dash.GetProperty("leads").GetProperty("new").GetInt32() >= 1);
        Assert.True(dash.GetProperty("speed").GetProperty("automatic").GetInt32() >= 1);
        Assert.Equal(7, dash.GetProperty("leads").GetProperty("byDay").GetArrayLength());

        // A second pass does not enrol them again.
        await Json(await AsAdmin.PostAsync($"{Ws}/journeys/run", null));
        Assert.Single((await Json(AsAdmin, $"{Ws}/contacts/{contactId}/journeys")).EnumerateArray(),
            j => j.GetProperty("journey").GetString() == "Speed-to-lead");
    }

    [Fact]
    public async Task Entering_a_stage_starts_its_journey_and_moving_on_stops_it_before_the_next_step()
    {
        var (contactId, leadId, stages) = await NewLead();
        await Ok(AsAdmin.PostAsJsonAsync($"{Ws}/leads/{leadId}/move", new { stageId = stages["Valuation done"] }));

        var engine = factory.Services.GetRequiredService<JourneyEngine>();
        await engine.RunOnceAsync(DateTime.UtcNow, CancellationToken.None);
        var post = (await Json(AsAdmin, $"{Ws}/contacts/{contactId}/journeys")).EnumerateArray()
            .Single(j => j.GetProperty("journey").GetString() == "Post-valuation");
        Assert.Equal("Active", post.GetProperty("status").GetString());   // the first message waits 2 hours
        Assert.Equal(0, post.GetProperty("nextStep").GetInt32());

        await Ok(AsAdmin.PostAsJsonAsync($"{Ws}/leads/{leadId}/move", new { stageId = stages["Listed"] }));
        await engine.RunOnceAsync(DateTime.UtcNow.AddHours(3), CancellationToken.None);
        post = (await Json(AsAdmin, $"{Ws}/contacts/{contactId}/journeys")).EnumerateArray()
            .Single(j => j.GetProperty("journey").GetString() == "Post-valuation");
        Assert.Equal("Stopped", post.GetProperty("status").GetString());
        Assert.Equal("The lead moved to Listed.", post.GetProperty("endReason").GetString());
    }

    [Fact]
    public async Task A_past_client_is_greeted_on_their_birthday_once()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/London")));
        var birthday = new DateOnly(1990, today.Month, today.Month == 2 && today.Day == 29 ? 28 : today.Day);
        var res = await AsAdmin.PostAsJsonAsync($"{Ws}/contacts", new
        {
            firstName = "Birthday", lastName = "Day9", email = Email(), tags = new[] { "past-client" }, birthday = birthday.ToString("yyyy-MM-dd")
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var contact = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(birthday.ToString("yyyy-MM-dd"), contact.GetProperty("birthday").GetString());
        var id = contact.GetProperty("id").GetString();

        await Json(await AsAdmin.PostAsync($"{Ws}/journeys/run", null));
        await Json(await AsAdmin.PostAsync($"{Ws}/journeys/run", null));
        var greeted = (await Json(AsAdmin, $"{Ws}/contacts/{id}/journeys")).EnumerateArray()
            .Where(j => j.GetProperty("journey").GetString() == "Past-client birthday").ToList();
        Assert.Single(greeted);
        Assert.Equal("Completed", greeted[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Only_managers_change_journeys_and_unknown_placeholders_are_refused()
    {
        var body = new
        {
            name = "Day9 test journey", description = "", trigger = "LeadCreated", pipelineId = (Guid?)null, stageId = (Guid?)null,
            tagFilter = "day9-never", stopOnReply = true, stopOnStageChange = true, skipImported = true, active = false,
            steps = new[] { new { delayMinutes = 0, action = "Message", channel = "Sms", subject = (string?)null, body = "Hi {first_name}",
                whatsAppTemplate = (string?)null, templateLanguage = (string?)null, templateParams = (string?)null } },
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Ben, "Agent").PostAsJsonAsync($"{Ws}/journeys", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsJsonAsync($"{Ws}/journeys", body)).StatusCode);

        var bad = await AsAdmin.PostAsJsonAsync($"{Ws}/journeys", body with { steps = new[] { body.steps[0] with { body = "Hi {nickname}" } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("{nickname}", await bad.Content.ReadAsStringAsync());

        var created = await AsAdmin.PostAsJsonAsync($"{Ws}/journeys", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var j = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(j.GetProperty("active").GetBoolean());
        var on = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/journeys/{j.GetProperty("id").GetString()}/active", new { active = true }));
        Assert.True(on.GetProperty("active").GetBoolean());
        await Ok(AsAdmin.PostAsJsonAsync($"{Ws}/journeys/{j.GetProperty("id").GetString()}/active", new { active = false }));

        Assert.True((await Json(factory.As(Ben, "Agent"), $"{Ws}/journeys")).GetArrayLength() >= 5);   // everyone may read them
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Ben, "Agent").PostAsync($"{Ws}/journeys/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.As(Ben, "Agent").GetAsync($"{Ws}/dashboard")).StatusCode);
    }

    // ---- helpers ----

    private async Task<(string ContactId, string LeadId, Dictionary<string, string> Stages)> NewLead()
    {
        var contact = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/contacts", new { firstName = "Stage", lastName = "Day9", email = Email() }));
        var contactId = contact.GetProperty("id").GetString()!;
        var sales = (await Json(AsAdmin, $"{Ws}/pipelines")).EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Sales");
        var stages = sales.GetProperty("stages").EnumerateArray()
            .ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("id").GetString()!);
        var lead = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/leads",
            new { contactId, pipelineId = sales.GetProperty("id").GetString(), title = "Day9 valuation", value = 300000 }));
        return (contactId, lead.GetProperty("id").GetString()!, stages);
    }

    private async Task<string> NewSource()
    {
        var res = await AsAdmin.PostAsJsonAsync($"{Ws}/intake/sources", new { kind = "WebForm", name = $"Day9 {Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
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

    private static string Email() => $"day9-{Guid.NewGuid():N}@example.com";

    private static string Phone() => $"07700 9{Random.Shared.Next(10000, 90000)}";
}
