using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GrowthDesk.Crm.Tests;

/// Day 13 voice booking agent and booking diary against the real database: the ElevenLabs agent's tools at
/// /api/hooks/voice/* (shared key, agent ID picks the workspace) and the team's Bookings screen. Every test uses its own
/// phone numbers (+447700 6xxxxx) and cancels what it books, so the diary doesn't fill up over many runs.
[Collection(CrmCollection.Name)]
public sealed class BookingTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task The_voice_tools_need_the_key_and_a_known_agent()
    {
        var body = new { agent_id = CrmFactory.VoiceAgentId };
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync("/api/hooks/voice/slots", body)).StatusCode);
        var wrong = factory.CreateClient();
        wrong.DefaultRequestHeaders.Add("X-Voice-Key", "not-the-key-not-the-key-not-the-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.PostAsJsonAsync("/api/hooks/voice/slots", body)).StatusCode);

        var stranger = await Voice("slots", new { agent_id = "agent_nobodyhere1234" });
        Assert.False(stranger.GetProperty("ok").GetBoolean());
        Assert.Contains("can't reach the booking diary", stranger.GetProperty("say").GetString());
    }

    [Fact]
    public async Task A_caller_books_and_cancels_through_the_voice_agent()
    {
        await EnsureAgent();
        var (phone, local) = Phone();
        var conversation = $"conv_test_{Guid.NewGuid():N}";

        var caller = await Voice("caller", new { agent_id = CrmFactory.VoiceAgentId, phone = local });
        Assert.False(caller.GetProperty("known_caller").GetBoolean());

        var slots = await Voice("slots", new { agent_id = CrmFactory.VoiceAgentId, day = "", part_of_day = "" });
        Assert.True(slots.GetProperty("ok").GetBoolean(), slots.GetProperty("say").GetString());
        Assert.StartsWith("Free times:", slots.GetProperty("say").GetString());
        var slot = slots.GetProperty("slots")[0];
        var slotId = slot.GetProperty("slot_id").GetString()!;

        var booked = await Voice("book", new
        {
            agent_id = CrmFactory.VoiceAgentId, conversation_id = conversation, slot_id = slotId, first_name = "Bella", last_name = "Day13",
            phone = local, notes = "12 Harbour Row, two-bed flat",
        });
        Assert.True(booked.GetProperty("ok").GetBoolean(), booked.GetProperty("say").GetString());
        Assert.StartsWith("Booked: property valuation on", booked.GetProperty("say").GetString());
        var bookingId = booked.GetProperty("booking_id").GetString()!;

        // the caller is now known, with the booking
        caller = await Voice("caller", new { agent_id = CrmFactory.VoiceAgentId, phone });
        Assert.Equal(("Bella", 1), (caller.GetProperty("first_name").GetString(), caller.GetProperty("bookings").GetArrayLength()));

        // in the calendar, by the voice agent
        var day = DayOf(slotId);
        var row = (await Json(AsAdmin, $"{Ws}/bookings?from={day}&days=1")).EnumerateArray().Single(b => b.GetProperty("id").GetString() == bookingId);
        Assert.Equal(("Bella Day13", "Voice agent", "Booked", "Property valuation"),
            (row.GetProperty("contactName").GetString(), row.GetProperty("by").GetString(), row.GetProperty("status").GetString(),
                row.GetProperty("title").GetString()));
        var contactId = row.GetProperty("contactId").GetString()!;

        // the call is in their call log, answered by the voice agent; the confirmation text is in the inbox thread
        var call = Assert.Single((await Json(AsAdmin, $"{Ws}/contacts/{contactId}/calls")).EnumerateArray().ToList());
        Assert.Equal(("Answered", "Voice agent"), (call.GetProperty("outcome").GetString(), call.GetProperty("agent").GetString()));
        var text = Assert.Single(await Thread(contactId));
        Assert.Equal(("Out", "Voice agent"), (text.GetProperty("direction").GetString(), text.GetProperty("by").GetString()));
        Assert.Contains("Hi Bella, your property valuation with Harbourline Estates is booked for", text.GetProperty("body").GetString());
        Assert.Contains(text.GetProperty("status").GetString(), new[] { "Queued", "Sent", "Deferred" });

        // the same slot can't be taken twice, and Bella can't hold two
        var (other, _) = Phone();
        var taken = await Voice("book", new { agent_id = CrmFactory.VoiceAgentId, slot_id = slotId, first_name = "Otto", phone = other });
        Assert.False(taken.GetProperty("ok").GetBoolean());
        Assert.Contains("has just been taken", taken.GetProperty("say").GetString());
        var second = slots.GetProperty("slots")[1].GetProperty("slot_id").GetString()!;
        var twice = await Voice("book", new { agent_id = CrmFactory.VoiceAgentId, slot_id = second, first_name = "Bella", phone });
        Assert.False(twice.GetProperty("ok").GetBoolean());
        Assert.Contains("already has a property valuation booked", twice.GetProperty("say").GetString());

        // she cancels: the booking is cancelled, a text says so, and the slot is free again
        var cancelled = await Voice("cancel", new { agent_id = CrmFactory.VoiceAgentId, conversation_id = $"conv_test_{Guid.NewGuid():N}", phone });
        Assert.True(cancelled.GetProperty("ok").GetBoolean(), cancelled.GetProperty("say").GetString());
        row = (await Json(AsAdmin, $"{Ws}/bookings?from={day}&days=1")).EnumerateArray().Single(b => b.GetProperty("id").GetString() == bookingId);
        Assert.Equal(("Cancelled", "Voice agent"), (row.GetProperty("status").GetString(), row.GetProperty("cancelledBy").GetString()));
        Assert.Contains("is cancelled", (await Thread(contactId))[^1].GetProperty("body").GetString());
        var again = await Voice("slots", new { agent_id = CrmFactory.VoiceAgentId, day });
        Assert.Contains(slotId, again.GetProperty("slots").EnumerateArray().Select(s => s.GetProperty("slot_id").GetString()));
        Assert.False((await Voice("cancel", new { agent_id = CrmFactory.VoiceAgentId, phone })).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task The_voice_agent_asks_again_when_it_misses_something()
    {
        await EnsureAgent();
        var unclear = await Voice("slots", new { agent_id = CrmFactory.VoiceAgentId, day = "whenever the moon is full" });
        Assert.Equal((false, true), (unclear.GetProperty("ok").GetBoolean(), unclear.GetProperty("say").GetString()!.Contains("Which day")));
        var sunday = await Voice("slots", new { agent_id = CrmFactory.VoiceAgentId, day = "Sunday" });
        Assert.False(sunday.GetProperty("ok").GetBoolean());
        Assert.Contains("nearest free times", sunday.GetProperty("say").GetString());
        Assert.NotEqual(0, sunday.GetProperty("slots").GetArrayLength());
        var noSlot = await Voice("book", new { agent_id = CrmFactory.VoiceAgentId, slot_id = "tomorrow at ten", first_name = "Ned", phone = Phone().E164 });
        Assert.Contains("pick one of the free times", noSlot.GetProperty("say").GetString());
        var slotId = (await Voice("slots", new { agent_id = CrmFactory.VoiceAgentId })).GetProperty("slots")[0].GetProperty("slot_id").GetString();
        var noPhone = await Voice("book", new { agent_id = CrmFactory.VoiceAgentId, slot_id = slotId, first_name = "Ned", phone = "12" });
        Assert.Contains("mobile number", noPhone.GetProperty("say").GetString());
    }

    [Fact]
    public async Task The_team_sees_adds_and_cancels_bookings()
    {
        var vera = factory.As(Vera, "Viewer");
        Assert.Equal(HttpStatusCode.OK, (await vera.GetAsync($"{Ws}/bookings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsJsonAsync($"{Ws}/bookings", new { firstName = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PutAsJsonAsync($"{Ws}/bookings/settings", new { minutes = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync($"{Ws}/bookings/settings", new { minutes = 7 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync($"{Ws}/bookings/settings", new { agentId = "nope" })).StatusCode);

        var settings = await Json(AsAdmin, $"{Ws}/bookings/settings");
        Assert.Equal(("Property valuation", 60, true), (settings.GetProperty("title").GetString(), settings.GetProperty("minutes").GetInt32(),
            settings.GetProperty("toolKeySet").GetBoolean()));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, settings.GetProperty("days").EnumerateArray().Select(d => d.GetInt32()));

        var slot = (await Json(AsAdmin, $"{Ws}/bookings/slots?part=afternoon")).EnumerateArray().First();
        var (phone, local) = Phone();
        var made = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/bookings", new
        {
            start = slot.GetProperty("start").GetDateTime(), firstName = "Tia", lastName = "Day13", phone = local, notes = "Rang the office",
        }));
        Assert.StartsWith("Booked:", made.GetProperty("say").GetString());
        var booking = made.GetProperty("booking");
        Assert.Equal(("Ava Admin", "Booked"), (booking.GetProperty("by").GetString(), booking.GetProperty("status").GetString()));
        var id = booking.GetProperty("id").GetString()!;
        var forContact = await Json(AsAdmin, $"{Ws}/contacts/{booking.GetProperty("contactId").GetString()}/bookings");
        Assert.Equal(id, Assert.Single(forContact.EnumerateArray().ToList()).GetProperty("id").GetString());

        // the team's booking needs SMS consent on record for its text: a new contact has none, so the text is blocked
        Assert.Equal("Blocked", booking.GetProperty("textStatus").GetString());

        var cancelled = await Json(await AsAdmin.PostAsync($"{Ws}/bookings/{id}/cancel", null));
        Assert.Equal("Cancelled", cancelled.GetProperty("booking").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsync($"{Ws}/bookings/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsync($"{Ws}/bookings/{id}/cancel", null)).StatusCode);
        _ = phone;

        var dash = await Json(AsAdmin, $"{Ws}/dashboard?days=7");
        Assert.True(dash.GetProperty("bookings").GetProperty("made").GetInt32() >= 1);
    }

    // ---- helpers ----

    private async Task EnsureAgent() =>
        await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/bookings/settings", new { enabled = true, agentId = CrmFactory.VoiceAgentId }));

    private async Task<JsonElement> Voice(string tool, object body)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Voice-Key", CrmFactory.VoiceKey);
        return await Json(await client.PostAsJsonAsync($"/api/hooks/voice/{tool}", body));
    }

    private async Task<List<JsonElement>> Thread(string contactId)
    {
        var started = await Json(await AsAdmin.PostAsync($"{Ws}/contacts/{contactId}/conversation", null));
        var view = await Json(AsAdmin, $"{Ws}/inbox/conversations/{started.GetProperty("conversationId").GetString()}");
        return view.GetProperty("messages").EnumerateArray().ToList();
    }

    /// The London date of a slot id, as the agent would say it.
    private static string DayOf(string slotId) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.Parse(slotId, null, System.Globalization.DateTimeStyles.AdjustToUniversal), London)
            .ToString("yyyy-MM-dd");

    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// A number of this test's own, as E.164 and the way a UK caller says it.
    private static (string E164, string Local) Phone()
    {
        var n = Random.Shared.Next(600000, 700000);
        return ($"+447700{n}", $"07700 {n}");
    }
}
