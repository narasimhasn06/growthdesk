using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 8 against the real database, with a scripted model in place of Gemini or Claude: labels, summary and a draft
/// for each inbound message; the approval queue (approve, edit, reject, who may); "needs a person" with no draft;
/// drafts going out of date; opt-outs; and the evaluation run. Each test makes its own people.
[Collection(CrmCollection.Name)]
public sealed class MessageAiTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";

    private static readonly ScriptedChatClient Chat = new();
    private static WebApplicationFactory<Program>? host;

    /// A second host on the same database whose IChatClient is the scripted one.
    private WebApplicationFactory<Program> AiHost => host ??= factory.WithWebHostBuilder(b =>
        b.ConfigureTestServices(s => s.AddSingleton<IChatClient>(Chat)));

    private HttpClient As(string email, string role)
    {
        var client = AiHost.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CrmFactory.TokenFor(email, role));
        return client;
    }

    private HttpClient AsAdmin => As(Admin, "Admin");

    [Fact]
    public async Task An_inbound_message_gets_labels_a_summary_and_a_draft_and_the_model_never_sees_the_name_or_email()
    {
        var (conversationId, view) = await Arrive("This is Nadia, could you value my flat on Saturday? Reply to nadia.day8@example.com");

        var c = view.GetProperty("conversation");
        Assert.Equal("Booking", c.GetProperty("aiCategory").GetString());
        Assert.Equal("Positive", c.GetProperty("aiMood").GetString());
        Assert.False(c.GetProperty("needsHuman").GetBoolean());
        Assert.True(c.GetProperty("hasDraft").GetBoolean());
        var ai = view.GetProperty("ai");
        Assert.True(ai.GetProperty("enabled").GetBoolean());
        Assert.Equal("The customer wants a valuation on Saturday.", ai.GetProperty("summary").GetString());
        Assert.StartsWith("Hi Nadia, thanks", ai.GetProperty("draft").GetProperty("body").GetString());
        Assert.Equal("Booking", view.GetProperty("messages")[0].GetProperty("aiCategory").GetString());

        var prompt = Chat.Prompts.Last(p => p.Contains("value my flat"));
        Assert.DoesNotContain("Nadia", prompt);
        Assert.DoesNotContain("nadia.day8@example.com", prompt);
        Assert.Contains("[customer]", prompt);

        var queue = await Json(AsAdmin, $"{Ws}/ai/drafts");
        var row = queue.EnumerateArray().Single(r => r.GetProperty("draft").GetProperty("conversationId").GetString() == conversationId);
        Assert.Equal("Allowed", row.GetProperty("verdict").GetString());   // they texted a moment ago
        Assert.Equal("Nadia Day8", row.GetProperty("contactName").GetString());
    }

    [Fact]
    public async Task Approving_an_edited_draft_sends_it_through_the_reply_path_and_it_cannot_be_approved_twice()
    {
        var (conversationId, view) = await Arrive("Could you value my flat on Saturday morning?");
        var draftId = view.GetProperty("ai").GetProperty("draft").GetProperty("id").GetString();

        var approved = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/ai/drafts/{draftId}/approve",
            new { body = "Hi Nadia, Saturday at 10 works. Ben will confirm by text." }));
        Assert.Equal("Edited", approved.GetProperty("draft").GetProperty("status").GetString());
        Assert.Equal("Allowed", approved.GetProperty("reply").GetProperty("verdict").GetString());
        Assert.Equal("Out", approved.GetProperty("reply").GetProperty("message").GetProperty("direction").GetString());

        var after = await Json(AsAdmin, $"{Ws}/inbox/conversations/{conversationId}");
        Assert.Equal(JsonValueKind.Null, after.GetProperty("ai").GetProperty("draft").ValueKind);
        Assert.Equal("Hi Nadia, Saturday at 10 works. Ben will confirm by text.",
            after.GetProperty("messages").EnumerateArray().Last().GetProperty("body").GetString());
        Assert.False(after.GetProperty("conversation").GetProperty("hasDraft").GetBoolean());

        var again = await AsAdmin.PostAsJsonAsync($"{Ws}/ai/drafts/{draftId}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task A_rejected_draft_leaves_the_queue_and_viewers_and_other_seats_cannot_act_on_drafts()
    {
        var (conversationId, view) = await Arrive("Could someone value my flat next week?");
        var draftId = view.GetProperty("ai").GetProperty("draft").GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.Forbidden,
            (await As(Vera, "Viewer").PostAsJsonAsync($"{Ws}/ai/drafts/{draftId}/approve", new { })).StatusCode);
        // Ben (a seat) only sees threads that are his; this new contact's thread is not.
        Assert.Equal(HttpStatusCode.NotFound,
            (await As(Ben, "Agent").PostAsJsonAsync($"{Ws}/ai/drafts/{draftId}/approve", new { })).StatusCode);
        Assert.DoesNotContain(draftId!, (await (await As(Ben, "Agent").GetAsync($"{Ws}/ai/drafts")).Content.ReadAsStringAsync()));

        var rejected = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/ai/drafts/{draftId}/reject", new { note = "Wrong day" }));
        Assert.Equal("Rejected", rejected.GetProperty("draft").GetProperty("status").GetString());
        var after = await Json(AsAdmin, $"{Ws}/inbox/conversations/{conversationId}");
        Assert.Equal(JsonValueKind.Null, after.GetProperty("ai").GetProperty("draft").ValueKind);
        var done = await Json(AsAdmin, $"{Ws}/ai/drafts?status=done");
        Assert.Contains(done.EnumerateArray(), r => r.GetProperty("draft").GetProperty("id").GetString() == draftId
            && r.GetProperty("draft").GetProperty("note").GetString() == "Wrong day");
    }

    [Fact]
    public async Task An_angry_message_or_an_unsafe_draft_goes_to_a_person_with_no_draft()
    {
        var (angryId, angry) = await Arrive("I'm furious, nobody called me back about the valuation.");
        Assert.True(angry.GetProperty("conversation").GetProperty("needsHuman").GetBoolean());
        Assert.Contains("angry", angry.GetProperty("conversation").GetProperty("humanReason").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JsonValueKind.Null, angry.GetProperty("ai").GetProperty("draft").ValueKind);
        var flagged = await Json(AsAdmin, $"{Ws}/inbox/conversations?review=human&take=200");
        Assert.Contains(flagged.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetString() == angryId);

        var (_, link) = await Arrive("Hi, could you send me the link to the listing?");
        Assert.True(link.GetProperty("conversation").GetProperty("needsHuman").GetBoolean());
        Assert.StartsWith("AI draft held back: The draft contained a link.",
            link.GetProperty("conversation").GetProperty("humanReason").GetString());
        Assert.Equal(JsonValueKind.Null, link.GetProperty("ai").GetProperty("draft").ValueKind);
    }

    [Fact]
    public async Task A_team_reply_makes_the_waiting_draft_out_of_date_and_stop_labels_the_thread_without_ai()
    {
        var phone = Phone();
        var (conversationId, view) = await Arrive("Could you value my flat on Saturday?", phone);
        var draftId = view.GetProperty("ai").GetProperty("draft").GetProperty("id").GetString();

        await Ok(AsAdmin.PostAsJsonAsync($"{Ws}/inbox/conversations/{conversationId}/reply", new { channel = "Sms", body = "On it, Nadia!" }));
        var done = await Json(AsAdmin, $"{Ws}/ai/drafts?status=done");
        var old = done.EnumerateArray().Single(r => r.GetProperty("draft").GetProperty("id").GetString() == draftId);
        Assert.Equal("Superseded", old.GetProperty("draft").GetProperty("status").GetString());

        var prompts = Chat.Prompts.Count;
        await Inbound(new { channel = "Sms", account = await Address(), from = phone, body = "STOP", externalId = $"SM{Guid.NewGuid():N}" });
        var after = await Json(AsAdmin, $"{Ws}/inbox/conversations/{conversationId}");
        Assert.Equal("OptOut", after.GetProperty("conversation").GetProperty("aiCategory").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("ai").GetProperty("draft").ValueKind);
        await Task.Delay(500);
        Assert.Equal(prompts, Chat.Prompts.Count);   // no model call for an opt-out
    }

    [Fact]
    public async Task The_evaluation_set_runs_scores_and_is_kept_and_only_managers_may_run_it()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await As(Ben, "Agent").PostAsync($"{Ws}/ai/eval", null)).StatusCode);

        var run = await Json(await AsAdmin.PostAsync($"{Ws}/ai/eval", null));
        Assert.Equal(10, run.GetProperty("cases").GetInt32());
        Assert.StartsWith("Scripted script-1", run.GetProperty("engine").GetString());
        Assert.InRange(run.GetProperty("score").GetInt32(), 0, 100);
        Assert.Equal(10, run.GetProperty("rows").GetArrayLength());

        var runs = await Json(AsAdmin, $"{Ws}/ai/eval");
        Assert.Equal(run.GetProperty("id").GetInt64(), runs[0].GetProperty("id").GetInt64());
        var status = await Json(AsAdmin, $"{Ws}/ai");
        Assert.Equal("Scripted", status.GetProperty("provider").GetString());
        Assert.True(status.GetProperty("suggestReplies").GetBoolean());
    }

    // ---- helpers ----

    /// Files an SMS from a new person (Nadia Day8) and waits until the scripted AI has labelled it.
    private async Task<(string ConversationId, JsonElement View)> Arrive(string text, string? phone = null)
    {
        var result = await Inbound(new
        {
            channel = "Sms", account = await Address(), from = phone ?? Phone(), fromName = "Nadia Day8", body = text,
            externalId = $"SM{Guid.NewGuid():N}",
        });
        Assert.Equal("Added", result.GetProperty("outcome").GetString());
        var id = result.GetProperty("conversationId").GetString()!;
        for (var i = 0; i < 60; i++)
        {
            var view = await Json(AsAdmin, $"{Ws}/inbox/conversations/{id}");
            if (view.GetProperty("conversation").GetProperty("aiCategory").ValueKind == JsonValueKind.String) return (id, view);
            await Task.Delay(250);
        }
        throw new Xunit.Sdk.XunitException("The AI worker did not label the message within 15 seconds.");
    }

    private async Task<JsonElement> Inbound(object body)
    {
        var client = AiHost.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Key", CrmFactory.InternalKey);
        return await Json(await client.PostAsJsonAsync("/internal/inbox/inbound", body));
    }

    private async Task<string> Address() =>
        (await Json(AsAdmin, $"{Ws}/inbox/channels")).EnumerateArray()
            .First(c => c.GetProperty("channel").GetString() == "Sms").GetProperty("address").GetString()!;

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

    /// A UK mobile no seed contact (+447700900xxx) or Day 6 test (+4477009[1-9]xxxx) uses.
    private static string Phone() => $"+447700{Random.Shared.Next(100000, 899999)}";
}
