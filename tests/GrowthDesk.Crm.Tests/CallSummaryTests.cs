using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Calls;

namespace GrowthDesk.Crm.Tests;

/// Day 14 against the real database: ElevenLabs' post-call webhook files the call and the analysis (rules here: no AI
/// in the tests) writes the summary, action items and a follow-up draft; the call list puts the caller first until the
/// team deals with them. Phones +447700 5xxxxx are this class's own.
[Collection(CrmCollection.Name)]
public sealed class CallSummaryTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";
    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task The_webhook_needs_a_valid_signature()
    {
        var body = Body($"conv_{Guid.NewGuid():N}", Phone().Local, "Asha");
        var res = await factory.CreateClient().PostAsync("/api/hooks/voice/post-call", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        var forged = new StringContent(body, Encoding.UTF8, "application/json");
        forged.Headers.Add("ElevenLabs-Signature", $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v0=deadbeef");
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsync("/api/hooks/voice/post-call", forged)).StatusCode);
    }

    [Fact]
    public async Task A_call_that_needs_a_call_back_gets_a_summary_a_draft_and_a_place_on_the_call_list()
    {
        await EnsureAgent();
        var (phone, local) = Phone();
        var conversation = $"conv_{Guid.NewGuid():N}";
        var filed = await Post(Body(conversation, local, "Asha"));
        Assert.Equal("Filed", filed.GetProperty("outcome").GetString());
        var callId = filed.GetProperty("callId").GetString()!;
        Assert.Equal("Duplicate", (await Post(Body(conversation, local, "Asha"))).GetProperty("outcome").GetString());   // a retry

        var call = await Analysed(callId);
        Assert.Equal(("Asha", "rules", true), (call.GetProperty("call").GetProperty("contactName").GetString(),
            call.GetProperty("call").GetProperty("analysedBy").GetString(), call.GetProperty("call").GetProperty("followUp").GetBoolean()));
        Assert.Equal("The caller wants to sell a flat soon and asked for a call back.", call.GetProperty("call").GetProperty("summary").GetString());
        Assert.Contains("Caller: I want to sell my flat soon. Could someone call me back?", call.GetProperty("transcript").GetString());
        Assert.Equal(("Pending", "Sms"), (call.GetProperty("call").GetProperty("draftStatus").GetString(),
            call.GetProperty("call").GetProperty("draftChannel").GetString()));
        var contactId = call.GetProperty("call").GetProperty("contactId").GetString()!;

        // the draft waits in the AI queue, with the call as its context
        var draftId = call.GetProperty("call").GetProperty("draftId").GetString()!;
        var row = (await Json(AsAdmin, $"{Ws}/ai/drafts")).EnumerateArray().Single(d => d.GetProperty("draft").GetProperty("id").GetString() == draftId);
        Assert.StartsWith("📞 Voice call:", row.GetProperty("customerMessage").GetString());
        Assert.StartsWith("Hi Asha, thanks for calling Harbourline Estates.", row.GetProperty("draft").GetProperty("body").GetString());

        // on today's call list, until the team deals with it
        Assert.Contains(await CallList(), r => r.GetProperty("contactId").GetString() == contactId
            && r.GetProperty("reasons")[0].GetString()!.StartsWith("Called the voice agent"));
        var done = await Json(await AsAdmin.PostAsync($"{Ws}/calls/{callId}/done", null));
        Assert.Equal("Ava Admin", done.GetProperty("followedUpBy").GetString());
        Assert.DoesNotContain(await CallList(), r => r.GetProperty("contactId").GetString() == contactId);
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsync($"{Ws}/calls/{callId}/done", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsync($"{Ws}/calls/{callId}/done", null)).StatusCode);
        _ = phone;
    }

    [Fact]
    public async Task Approving_the_follow_up_sends_it_and_takes_them_off_the_list()
    {
        await EnsureAgent();
        var (_, local) = Phone();
        var filed = await Post(Body($"conv_{Guid.NewGuid():N}", local, "Bram"));
        var call = await Analysed(filed.GetProperty("callId").GetString()!);
        var contactId = call.GetProperty("call").GetProperty("contactId").GetString()!;
        var draftId = call.GetProperty("call").GetProperty("draftId").GetString()!;
        var approved = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/ai/drafts/{draftId}/approve", new { }));
        Assert.Contains(approved.GetProperty("reply").GetProperty("verdict").GetString(), new[] { "Allowed", "Deferred" });   // the call's window
        Assert.DoesNotContain(await CallList(), r => r.GetProperty("contactId").GetString() == contactId);
    }

    [Fact]
    public async Task A_call_that_booked_a_valuation_joins_the_booking_and_needs_no_draft()
    {
        await EnsureAgent();
        var startMark = Guid.CreateVersion7().ToString();
        var (phone, local) = Phone();
        var conversation = $"conv_{Guid.NewGuid():N}";
        var slot = (await Voice("slots", new { agent_id = CrmFactory.VoiceAgentId })).GetProperty("slots")[0].GetProperty("slot_id").GetString();
        var booked = await Voice("book", new
        {
            agent_id = CrmFactory.VoiceAgentId, conversation_id = conversation, slot_id = slot, first_name = "Cleo", phone = local,
        });
        Assert.True(booked.GetProperty("ok").GetBoolean(), booked.GetProperty("say").GetString());

        var filed = await Post(Body(conversation, local, "Cleo"));
        var call = await Analysed(filed.GetProperty("callId").GetString()!);
        Assert.False(call.GetProperty("call").GetProperty("followUp").GetBoolean());
        Assert.Equal(JsonValueKind.Null, call.GetProperty("call").GetProperty("draftId").ValueKind);
        Assert.Contains("Valuation booked for", call.GetProperty("call").GetProperty("actions")[0].GetString());
        var contactId = call.GetProperty("call").GetProperty("contactId").GetString()!;
        // One call, not two. The number is random, so an earlier run against the same test database may have used it
        // already: count only the calls stored during this test. Ids are version 7 GUIDs, which sort by the time they were made.
        Assert.Single((await Json(AsAdmin, $"{Ws}/contacts/{contactId}/calls")).EnumerateArray(),
            c => string.CompareOrdinal(c.GetProperty("id").GetString(), startMark) >= 0);

        await Voice("cancel", new { agent_id = CrmFactory.VoiceAgentId, phone });   // free the slot again
    }

    [Fact]
    public async Task A_caller_who_gave_no_number_is_filed_for_managers_only()
    {
        await EnsureAgent();
        var filed = await Post(Body($"conv_{Guid.NewGuid():N}", null, null));
        Assert.Equal(JsonValueKind.Null, filed.GetProperty("contactId").ValueKind);
        var call = await Analysed(filed.GetProperty("callId").GetString()!);
        Assert.False(call.GetProperty("call").GetProperty("followUp").GetBoolean());   // nobody to follow up
        Assert.Equal(HttpStatusCode.NotFound,
            (await factory.As(Vera, "Viewer").GetAsync($"{Ws}/calls/{filed.GetProperty("callId").GetString()}")).StatusCode);
    }

    [Fact]
    public async Task Managers_can_send_the_call_list_now()
    {
        var sent = await Json(await AsAdmin.PostAsync($"{Ws}/call-list/send", null));
        Assert.Equal("Off", sent.GetProperty("telegram").GetString());   // no Messaging service in the tests
        var view = await Json(AsAdmin, $"{Ws}/call-list");
        Assert.True(view.GetProperty("enabled").GetBoolean());
        Assert.Equal(sent.GetProperty("day").GetString(), view.GetProperty("sentOn").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsync($"{Ws}/call-list/send", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PutAsJsonAsync($"{Ws}/call-list/settings", new { hour = 3 })).StatusCode);
    }

    // ---- helpers ----

    private async Task<List<JsonElement>> CallList() =>
        (await Json(AsAdmin, $"{Ws}/call-list?take=50")).GetProperty("rows").EnumerateArray().ToList();

    /// Waits for CallAiWorker (a background service in the test host) to analyse the call.
    private async Task<JsonElement> Analysed(string callId)
    {
        for (var i = 0; i < 50; i++)
        {
            var call = await Json(AsAdmin, $"{Ws}/calls/{callId}");
            if (call.GetProperty("call").GetProperty("analysedBy").ValueKind != JsonValueKind.Null) return call;
            await Task.Delay(100);
        }
        throw new TimeoutException("The call was not analysed in 5 seconds.");
    }

    private async Task EnsureAgent() =>
        await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/bookings/settings", new { enabled = true, agentId = CrmFactory.VoiceAgentId }));

    private async Task<JsonElement> Post(string body)
    {
        var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var content = new StringContent(body, Encoding.UTF8, "application/json");
        content.Headers.Add("ElevenLabs-Signature", $"t={t},v0={PostCallParser.Sign(t, body, CrmFactory.WebhookSecret)}");
        return await Json(await factory.CreateClient().PostAsync("/api/hooks/voice/post-call", content));
    }

    private async Task<JsonElement> Voice(string tool, object body)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Voice-Key", CrmFactory.VoiceKey);
        return await Json(await client.PostAsJsonAsync($"/api/hooks/voice/{tool}", body));
    }

    private static string Body(string conversation, string? phone, string? name) => JsonSerializer.Serialize(new
    {
        type = "post_call_transcription",
        event_timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        data = new
        {
            agent_id = CrmFactory.VoiceAgentId,
            conversation_id = conversation,
            status = "done",
            transcript = new object[]
            {
                new { role = "agent", message = "Hi, thanks for calling Harbourline Estates.", tool_calls = (object?)null },
                new { role = "user", message = "I want to sell my flat soon. Could someone call me back?", tool_calls = (object?)null },
                phone is null
                    ? new { role = "agent", message = "Of course.", tool_calls = (object?)null }
                    : new
                    {
                        role = "agent", message = "Of course.",
                        tool_calls = (object?)new[] { new { tool_name = "find_caller", params_as_json = JsonSerializer.Serialize(new { phone }) } },
                    },
            },
            metadata = new { start_time_unix_secs = DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeSeconds(), call_duration_secs = 64 },
            analysis = new
            {
                call_successful = "success", call_summary_title = "Call back request",
                transcript_summary = "The caller wants to sell a flat soon and asked for a call back.",
                data_collection_results = new
                {
                    caller_name = new { value = name }, caller_intent = new { value = "sell a flat" }, timeline = new { value = "soon" },
                },
            },
        },
    });

    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static (string E164, string Local) Phone()
    {
        var n = Random.Shared.Next(500000, 600000);
        return ($"+447700{n}", $"07700 {n}");
    }
}
