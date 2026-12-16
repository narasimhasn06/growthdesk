using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Consent;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 12 missed-call text-back against the real database: calls reported by the Messaging service (Twilio Voice)
/// to Harbourline's number. A missed call from a new number makes the contact, logs the call and queues one text;
/// a second call soon after isn't texted again; an answered call is only logged. Every test uses its own number.
[Collection(CrmCollection.Name)]
public sealed class CallTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task A_missed_call_from_a_new_number_logs_the_call_and_queues_one_text()
    {
        var phone = Phone();
        var r = await Completed(phone, $"CA{Guid.NewGuid():N}", "missed", "no-answer", name: "Callum Day12");
        Assert.Equal("Added", r.GetProperty("outcome").GetString());
        var contactId = r.GetProperty("contactId").GetString()!;
        var textBack = r.GetProperty("textBack").GetString()!;
        Assert.True(textBack.StartsWith("Queued") || textBack.StartsWith("Deferred"), textBack);   // deferred at night in London

        var contact = await Json(AsAdmin, $"{Ws}/contacts/{contactId}");
        Assert.Equal(("Callum", "Phone call"), (contact.GetProperty("firstName").GetString(), contact.GetProperty("source").GetString()));
        var call = Assert.Single((await Json(AsAdmin, $"{Ws}/contacts/{contactId}/calls")).EnumerateArray().ToList());
        Assert.Equal(("Missed", "no answer"), (call.GetProperty("outcome").GetString(), call.GetProperty("reason").GetString()));

        var messages = await Thread(contactId);
        var text = Assert.Single(messages);
        Assert.Equal(("Out", "Missed-call text-back"), (text.GetProperty("direction").GetString(), text.GetProperty("by").GetString()));
        Assert.Contains("Hi Callum, sorry we missed your call to Harbourline Estates", text.GetProperty("body").GetString());

        // the outbox checks again when it sends: the call still counts as them getting in touch, so it isn't blocked
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessDueAsync(DateTime.UtcNow.AddSeconds(5), CancellationToken.None);
        var status = Assert.Single(await Thread(contactId)).GetProperty("status").GetString();
        Assert.Contains(status, new[] { "Sent", "Deferred" });   // Sent (a dry run) in the day, still Deferred at night in London

        // they call again an hour later: logged, not texted twice
        var again = await Completed(phone, $"CA{Guid.NewGuid():N}", "missed", "busy");
        Assert.StartsWith("Skipped", again.GetProperty("textBack").GetString());
        Assert.Equal(2, (await Json(AsAdmin, $"{Ws}/contacts/{contactId}/calls")).GetArrayLength());
        Assert.Single(await Thread(contactId));
    }

    [Fact]
    public async Task A_retried_webhook_is_filed_once()
    {
        var (phone, sid) = (Phone(), $"CA{Guid.NewGuid():N}");
        Assert.Equal("Added", (await Completed(phone, sid, "missed", "no-answer")).GetProperty("outcome").GetString());
        Assert.Equal("Duplicate", (await Completed(phone, sid, "missed", "no-answer")).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task An_answered_call_is_logged_without_a_text()
    {
        var r = await Completed(Phone(), $"CA{Guid.NewGuid():N}", "answered", null, seconds: 95);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("textBack").ValueKind);
        var call = Assert.Single((await Json(AsAdmin, $"{Ws}/contacts/{r.GetProperty("contactId").GetString()}/calls")).EnumerateArray().ToList());
        Assert.Equal(("Answered", 95), (call.GetProperty("outcome").GetString(), call.GetProperty("durationSeconds").GetInt32()));
    }

    [Fact]
    public async Task Unknown_numbers_and_withheld_callers_are_ignored()
    {
        var plan = await Json(await Internal().PostAsJsonAsync("/internal/calls/incoming", new { account = "+15005550000", from = Phone() }));
        Assert.Equal("Ignored", plan.GetProperty("action").GetString());
        var withheld = await Json(await Internal().PostAsJsonAsync("/internal/calls/completed", new
        {
            account = await Address(), from = "anonymous", callSid = $"CA{Guid.NewGuid():N}", outcome = "missed",
        }));
        Assert.Equal("Ignored", withheld.GetProperty("outcome").GetString());
        var noKey = await factory.CreateClient().PostAsJsonAsync("/internal/calls/incoming", new { account = await Address(), from = Phone() });
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
    }

    [Fact]
    public async Task A_call_rings_the_teams_phone_once_a_manager_adds_one()
    {
        var view = await Json(AsAdmin, $"{Ws}/calls/settings");
        Assert.True(view.GetProperty("enabled").GetBoolean());
        Assert.False((await Json(AsAdmin, "/api/crm/w/falcon/calls/settings")).GetProperty("enabled").GetBoolean());
        var plan = await Json(await Internal().PostAsJsonAsync("/internal/calls/incoming", new { account = await Address(), from = Phone() }));
        Assert.Equal(("Missed", "No phone to ring"), (plan.GetProperty("action").GetString(), plan.GetProperty("reason").GetString()));

        Assert.Equal(HttpStatusCode.Forbidden,
            (await factory.As(Vera, "Viewer").PutAsJsonAsync($"{Ws}/calls/settings", new { forwardTo = "07700 900123" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync($"{Ws}/calls/settings", new { forwardTo = "12" })).StatusCode);

        var saved = await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/calls/settings", new { forwardTo = "07700 900123" }));
        Assert.Equal("+447700900123", saved.GetProperty("forwardTo").GetString());
        try
        {
            plan = await Json(await Internal().PostAsJsonAsync("/internal/calls/incoming", new { account = await Address(), from = Phone() }));
            Assert.Equal(("Ring", "+447700900123", 20),
                (plan.GetProperty("action").GetString(), plan.GetProperty("forwardTo").GetString(), plan.GetProperty("ringSeconds").GetInt32()));
        }
        finally
        {
            await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/calls/settings", new { forwardTo = "" }));   // back as the other tests expect
        }
    }

    [Fact]
    public async Task Managers_can_simulate_a_missed_call()
    {
        var r = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/calls/simulate", new { from = Phone(), name = "Sim Caller" }));
        Assert.Equal("Added", r.GetProperty("outcome").GetString());
        Assert.NotEqual(JsonValueKind.Null, r.GetProperty("textBack").ValueKind);
        var viewer = await factory.As(Vera, "Viewer").PostAsJsonAsync($"{Ws}/calls/simulate", new { from = Phone() });
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
    }

    // ---- helpers ----

    private async Task<JsonElement> Completed(string phone, string sid, string outcome, string? reason, string? name = null, int? seconds = null) =>
        await Json(await Internal().PostAsJsonAsync("/internal/calls/completed", new
        {
            account = await Address(), from = phone, fromName = name, callSid = sid, outcome, reason, durationSeconds = seconds,
        }));

    private async Task<List<JsonElement>> Thread(string contactId)
    {
        var started = await Json(await AsAdmin.PostAsync($"{Ws}/contacts/{contactId}/conversation", null));
        var view = await Json(AsAdmin, $"{Ws}/inbox/conversations/{started.GetProperty("conversationId").GetString()}");
        return view.GetProperty("messages").EnumerateArray().ToList();
    }

    private HttpClient Internal()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Key", CrmFactory.InternalKey);
        return client;
    }

    private async Task<string> Address() =>
        (await Json(AsAdmin, $"{Ws}/inbox/channels")).EnumerateArray()
            .First(c => c.GetProperty("channel").GetString() == "Sms").GetProperty("address").GetString()!;

    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Phone() => $"+447700{Random.Shared.Next(700000, 800000)}";   // the 8xxxxx and 9xxxxx numbers are other tests'
}
