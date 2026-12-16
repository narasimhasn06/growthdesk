using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GrowthDesk.Crm.Tests;

/// Day 11 AI texter against the real database (AI off in the tests, so the patterns read the replies). A Harbourline
/// lead from a web form who replies by SMS is asked three questions and ends qualified; a question about fees, two
/// unclear replies or a person replying hand the thread to the team; a lead typed in by the team is never texted.
/// The texter works off the request path, so the tests wait for its reply. Every test makes its own lead.
[Collection(CrmCollection.Name)]
public sealed class TexterTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task A_form_lead_is_asked_three_questions_and_ends_qualified_with_the_answers_on_the_lead()
    {
        var (phone, leadId) = await FormLead();
        var conversation = (await Sms(phone, "Hi, after 5pm is a good time to call")).GetProperty("conversationId").GetString()!;

        var messages = await WaitForMessages(conversation, 2);
        var first = messages[1];
        Assert.Equal(("Out", "AI texter"), (first.GetProperty("direction").GetString(), first.GetProperty("by").GetString()));
        Assert.Contains("Question 1 of 3: When are you hoping to move?", first.GetProperty("body").GetString());

        await Sms(phone, "Next spring");
        Assert.Contains("Question 2 of 3", (await WaitForMessages(conversation, 4))[3].GetProperty("body").GetString());
        await Sms(phone, "around £450k");
        Assert.Contains("Question 3 of 3", (await WaitForMessages(conversation, 6))[5].GetProperty("body").GetString());
        await Sms(phone, "Clapham");
        messages = await WaitForMessages(conversation, 8);
        Assert.Contains("that's everything we need", messages[7].GetProperty("body").GetString());

        var q = await Json(AsAdmin, $"{Ws}/leads/{leadId}/qualify");
        Assert.Equal("Qualified", q.GetProperty("status").GetString());
        Assert.Equal("Next spring", q.GetProperty("timeframe").GetString());
        Assert.Contains("450k", q.GetProperty("budget").GetString());
        Assert.Equal("Clapham", q.GetProperty("area").GetString());
        var lead = await Json(AsAdmin, $"{Ws}/leads/{leadId}");
        Assert.Contains("AI texter: when: Next spring", lead.GetProperty("notes").GetString());

        var (row, _) = await Thread(conversation);
        Assert.Equal(0, row.GetProperty("unread").GetInt32());   // every reply was answered
        Assert.False(row.GetProperty("needsHuman").GetBoolean());

        // Qualified: a later message is for the team, the texter stays out
        await Sms(phone, "Thanks!");
        await Task.Delay(500);
        Assert.Equal(9, (await Thread(conversation)).Messages.Count);
        var dash = await Json(AsAdmin, $"{Ws}/dashboard?days=7");
        Assert.True(dash.GetProperty("texter").GetProperty("qualified").GetInt32() >= 1);
    }

    [Fact]
    public async Task A_question_about_fees_hands_the_thread_to_a_person_until_it_is_handed_back()
    {
        var (phone, leadId) = await FormLead();
        var conversation = (await Sms(phone, "Hello")).GetProperty("conversationId").GetString()!;
        await WaitForMessages(conversation, 2);

        await Sms(phone, "How much is your commission?");
        var messages = await WaitForMessages(conversation, 4);
        Assert.Contains("passed this to a member of our team", messages[3].GetProperty("body").GetString());
        var (row, _) = await Thread(conversation);
        Assert.True(row.GetProperty("needsHuman").GetBoolean());
        Assert.Equal("Staff", row.GetProperty("botStage").GetString());
        var q = await Json(AsAdmin, $"{Ws}/leads/{leadId}/qualify");
        Assert.Equal(("HandedOver", "Asked about prices or fees."), (q.GetProperty("status").GetString(), q.GetProperty("reason").GetString()));

        // quiet while a person has it
        await Sms(phone, "Hello? Anyone?");
        await Task.Delay(500);
        Assert.Equal(5, (await Thread(conversation)).Messages.Count);

        // handed back: the texter carries on where it was
        await Ok(AsAdmin.PostAsync($"{Ws}/inbox/conversations/{conversation}/bot", null));
        await Sms(phone, "In 2 months");
        messages = await WaitForMessages(conversation, 7);
        Assert.Contains("Question 2 of 3", messages[6].GetProperty("body").GetString());
        Assert.Equal("Asking", (await Json(AsAdmin, $"{Ws}/leads/{leadId}/qualify")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Two_replies_that_answer_nothing_hand_the_thread_over()
    {
        var (phone, leadId) = await FormLead();
        var conversation = (await Sms(phone, "hi")).GetProperty("conversationId").GetString()!;
        await WaitForMessages(conversation, 2);                       // the first question; "hi" is not a miss
        await Sms(phone, "blah");
        Assert.Contains("Sorry, I didn't catch that", (await WaitForMessages(conversation, 4))[3].GetProperty("body").GetString());
        await Sms(phone, "whatever");
        Assert.Contains("passed this to a member of our team", (await WaitForMessages(conversation, 6))[5].GetProperty("body").GetString());
        Assert.Equal("Two replies in a row didn't answer the question.",
            (await Json(AsAdmin, $"{Ws}/leads/{leadId}/qualify")).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_person_replying_takes_over_from_the_texter()
    {
        var (phone, leadId) = await FormLead();
        var conversation = (await Sms(phone, "hi")).GetProperty("conversationId").GetString()!;
        await WaitForMessages(conversation, 2);
        await Ok(AsAdmin.PostAsJsonAsync($"{Ws}/inbox/conversations/{conversation}/reply",
            new { channel = "Sms", body = "Hi, it's Ava from Harbourline. When suits you for a call?" }));

        await Sms(phone, "Next month");
        await Task.Delay(500);
        var (_, messages) = await Thread(conversation);
        Assert.Equal(4, messages.Count);
        Assert.Equal("In", messages[3].GetProperty("direction").GetString());
        var q = await Json(AsAdmin, $"{Ws}/leads/{leadId}/qualify");
        Assert.Equal(("HandedOver", "A team member replied."), (q.GetProperty("status").GetString(), q.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task A_lead_typed_in_by_the_team_is_never_texted()
    {
        var phone = Phone();
        var contact = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/contacts",
            new { firstName = "Manual", lastName = "Day11", email = Email(), phone }));
        await Ok(AsAdmin.PostAsJsonAsync($"{Ws}/leads", new { contactId = contact.GetProperty("id").GetString(), title = "Day 11 manual" }));

        var conversation = (await Sms(phone, "Is the flat still available?")).GetProperty("conversationId").GetString()!;
        await Task.Delay(800);
        Assert.Single((await Thread(conversation)).Messages);
    }

    [Fact]
    public async Task Texter_settings_are_for_managers_and_questions_may_not_carry_links_or_prices()
    {
        var view = await Json(AsAdmin, $"{Ws}/texter");
        Assert.True(view.GetProperty("enabled").GetBoolean());
        Assert.Equal("When are you hoping to move?", view.GetProperty("timeframeQuestion").GetString());
        Assert.False((await Json(AsAdmin, "/api/crm/w/falcon/texter")).GetProperty("enabled").GetBoolean());

        var viewer = await factory.As(Vera, "Viewer").PutAsJsonAsync($"{Ws}/texter", new { enabled = false });
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        var link = await AsAdmin.PutAsJsonAsync($"{Ws}/texter", new { areaQuestion = "Pick an area at https://example.com/areas" });
        Assert.Equal(HttpStatusCode.BadRequest, link.StatusCode);
        var price = await AsAdmin.PutAsJsonAsync($"{Ws}/texter", new { budgetQuestion = "Is your budget over £500k?" });
        Assert.Equal(HttpStatusCode.BadRequest, price.StatusCode);
    }

    // ---- helpers ----

    /// A new Harbourline lead from a web form with a phone (no journey pass runs, so nobody has texted them yet).
    private async Task<(string Phone, string LeadId)> FormLead()
    {
        var res = await AsAdmin.PostAsJsonAsync($"{Ws}/intake/sources", new { kind = "WebForm", name = $"Day11 {Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var key = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        var hook = factory.CreateClient();
        hook.DefaultRequestHeaders.Add("X-GrowthDesk-Key", key);
        var phone = Phone();
        var result = (await Json(await hook.PostAsJsonAsync("/api/hooks/harbourline", new
        {
            firstName = "Texty", lastName = "Day11", email = Email(), phone, message = "Looking to buy a flat", consent = "yes",
        }))).GetProperty("results")[0];
        return (phone, result.GetProperty("leadId").GetString()!);
    }

    private async Task<JsonElement> Sms(string phone, string body) => await Json(await Internal().PostAsJsonAsync("/internal/inbox/inbound", new
    {
        channel = "Sms", account = await Address(), from = phone, body, externalId = $"SM{Guid.NewGuid():N}",
    }));

    /// The texter answers off the request path: wait (up to 10 s) until the thread has this many messages.
    private async Task<List<JsonElement>> WaitForMessages(string conversation, int count)
    {
        for (var i = 0; i < 50; i++)
        {
            var (_, messages) = await Thread(conversation);
            if (messages.Count >= count) return messages;
            await Task.Delay(200);
        }
        var (_, last) = await Thread(conversation);
        Assert.Fail($"Expected {count} messages, found {last.Count}: " +
            string.Join(" | ", last.Select(m => m.GetProperty("body").GetString())));
        return last;
    }

    private async Task<(JsonElement Row, List<JsonElement> Messages)> Thread(string conversation)
    {
        var view = await Json(AsAdmin, $"{Ws}/inbox/conversations/{conversation}");
        return (view.GetProperty("conversation"), view.GetProperty("messages").EnumerateArray().ToList());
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

    private static string Email() => $"day11-{Guid.NewGuid():N}@example.com";

    private static string Phone() => $"+447700{Random.Shared.Next(800000, 900000)}";   // the 9xxxxx numbers are the other tests'
}
