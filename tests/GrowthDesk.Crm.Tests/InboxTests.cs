using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Consent;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 6 inbox against the real database: inbound messages from the Messaging service, one thread per contact,
/// opt-out keywords, replies through the send check, the web chat widget and who sees what.
/// Every test makes its own people (random phones and emails), so re-runs pass on the same database.
[Collection(CrmCollection.Name)]
public sealed class InboxTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Vera = "viewer@growthdesk.test";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task An_sms_from_a_known_contact_lands_in_their_conversation_and_a_retry_is_a_duplicate()
    {
        var phone = Phone();
        var contactId = await NewContact("harbourline", phone);
        var account = await Address("harbourline", "Sms");
        var id = $"SM{Guid.NewGuid():N}";

        var first = await Inbound(new { channel = "Sms", account, from = phone, body = "Is the flat still available?", externalId = id });
        Assert.Equal("Added", first.GetProperty("outcome").GetString());
        Assert.Equal(contactId, first.GetProperty("contactId").GetString());
        Assert.False(first.GetProperty("newContact").GetBoolean());
        var again = await Inbound(new { channel = "Sms", account, from = phone, body = "Is the flat still available?", externalId = id });
        Assert.Equal("Duplicate", again.GetProperty("outcome").GetString());

        var view = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations/{first.GetProperty("conversationId").GetString()}");
        Assert.Equal(1, view.GetProperty("conversation").GetProperty("unread").GetInt32());
        var messages = view.GetProperty("messages").EnumerateArray().ToList();
        Assert.Single(messages);
        Assert.Equal("In", messages[0].GetProperty("direction").GetString());
        Assert.Equal("Received", messages[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_new_whatsapp_number_becomes_a_new_contact_in_the_workspace_that_owns_the_number()
    {
        var phone = Phone();
        var result = await Inbound(new
        {
            channel = "WhatsApp", account = await Address("falcon", "WhatsApp"), from = phone, fromName = "Test Parent",
            body = "مرحبا", externalId = $"wamid.{Guid.NewGuid():N}",
        });
        Assert.Equal("Added", result.GetProperty("outcome").GetString());
        Assert.True(result.GetProperty("newContact").GetBoolean());

        var contact = await Json(AsAdmin, $"/api/crm/w/falcon/contacts/{result.GetProperty("contactId").GetString()}");
        var c = contact.TryGetProperty("contact", out var inner) ? inner : contact;
        Assert.Equal("Test", c.GetProperty("firstName").GetString());
        Assert.Equal("Inbox: WhatsApp", c.GetProperty("source").GetString());
        // Harbourline doesn't see Falcon's new contact
        Assert.Equal(HttpStatusCode.NotFound,
            (await AsAdmin.GetAsync($"/api/crm/w/harbourline/inbox/conversations/{result.GetProperty("conversationId").GetString()}")).StatusCode);
    }

    [Fact]
    public async Task Internal_endpoints_need_the_key_and_unknown_addresses_are_ignored()
    {
        var plain = await factory.CreateClient().PostAsJsonAsync("/internal/inbox/inbound",
            new { channel = "Sms", account = "+447700900999", from = Phone(), body = "hi" });
        Assert.Equal(HttpStatusCode.Unauthorized, plain.StatusCode);

        var nobody = await Inbound(new { channel = "Sms", account = "+15005550000", from = Phone(), body = "hi" });
        Assert.Equal("Ignored", nobody.GetProperty("outcome").GetString());

        var receipt = await Internal().PostAsJsonAsync("/internal/inbox/status",
            new { channel = "Sms", externalId = "SMnotours", status = "Delivered" });
        Assert.True(receipt.IsSuccessStatusCode);
        Assert.False((await receipt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("updated").GetBoolean());
    }

    [Fact]
    public async Task Stop_by_sms_withdraws_every_channel()
    {
        var phone = Phone();
        var contactId = await NewContact("harbourline", phone);
        await Ok(AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/contacts/{contactId}/consent",
            new { channels = new[] { "Email", "Sms" }, source = "Verbal, on a call" }));

        var result = await Inbound(new { channel = "Sms", account = await Address("harbourline", "Sms"), from = phone, body = "Stop",
            externalId = $"SM{Guid.NewGuid():N}" });
        Assert.True(result.GetProperty("optedOut").GetBoolean());

        var consent = await Json(AsAdmin, $"/api/crm/w/harbourline/contacts/{contactId}/consent");
        Assert.True(consent.GetProperty("optedOut").GetBoolean());
        Assert.All(consent.GetProperty("channels").EnumerateArray(), c => Assert.Equal("Withdrawn", c.GetProperty("status").GetString()));
        var reply = await Json(await AsAdmin.PostAsJsonAsync(
            $"/api/crm/w/harbourline/inbox/conversations/{result.GetProperty("conversationId").GetString()}/reply",
            new { channel = "Sms", body = "Sorry to see you go" }));
        Assert.Equal("Blocked", reply.GetProperty("verdict").GetString());   // the 24-hour window never beats an opt-out
    }

    [Fact]
    public async Task A_reply_to_someone_who_just_wrote_goes_out_without_a_consent_record()
    {
        var phone = Phone();
        var inbound = await Inbound(new { channel = "Sms", account = await Address("harbourline", "Sms"), from = phone,
            body = "Can I book a viewing?", externalId = $"SM{Guid.NewGuid():N}" });
        var conversation = inbound.GetProperty("conversationId").GetString();

        var reply = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/inbox/conversations/{conversation}/reply",
            new { channel = "Sms", body = "Yes: Saturday at 11?" }));
        Assert.Equal("Allowed", reply.GetProperty("verdict").GetString());
        Assert.Contains("Replying to their SMS message", reply.GetProperty("reason").GetString());
        Assert.Equal("Queued", reply.GetProperty("message").GetProperty("status").GetString());

        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessDueAsync(DateTime.UtcNow.AddSeconds(5), CancellationToken.None);
        var view = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations/{conversation}");
        var sent = view.GetProperty("messages").EnumerateArray().Last();
        Assert.Equal("Out", sent.GetProperty("direction").GetString());
        Assert.Equal("Sent", sent.GetProperty("status").GetString());
        Assert.StartsWith("Dry run", sent.GetProperty("detail").GetString());   // no Messaging service in the tests
        Assert.Equal(0, view.GetProperty("conversation").GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task Writing_first_without_consent_is_blocked_and_kept_in_the_thread()
    {
        var contactId = await NewContact("northpaw", Phone());
        var start = await Json(await AsAdmin.PostAsync($"/api/crm/w/northpaw/contacts/{contactId}/conversation", null));
        var conversation = start.GetProperty("conversationId").GetString();
        var reply = await Json(await AsAdmin.PostAsJsonAsync($"/api/crm/w/northpaw/inbox/conversations/{conversation}/reply",
            new { channel = "WhatsApp", body = "Hello from Northpaw" }));
        Assert.Equal("Blocked", reply.GetProperty("verdict").GetString());
        var view = await Json(AsAdmin, $"/api/crm/w/northpaw/inbox/conversations/{conversation}");
        Assert.Equal("Blocked", view.GetProperty("messages")[0].GetProperty("status").GetString());
        var options = view.GetProperty("replyOptions").EnumerateArray().ToDictionary(o => o.GetProperty("channel").GetString()!,
            o => o.GetProperty("verdict").GetString());
        Assert.Equal("Blocked", options["Telegram"]);
        Assert.Equal("Blocked", options["WebChat"]);
    }

    [Fact]
    public async Task The_chat_widget_round_trip()
    {
        var key = await Address("harbourline", "WebChat");
        var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await anon.PostAsJsonAsync("/api/hooks/harbourline/chat/sessions", new { key = "wk_wrong0000000000000000" })).StatusCode);
        var name = $"Wendy {Guid.NewGuid():N}"[..14];
        var started = await Json(await anon.PostAsJsonAsync("/api/hooks/harbourline/chat/sessions", new { key, name }));
        var token = started.GetProperty("token").GetString()!;
        Assert.Contains("Harbourline", started.GetProperty("workspace").GetString());

        var chat = factory.CreateClient();
        chat.DefaultRequestHeaders.Add("X-Chat-Session", token);
        await Ok(chat.PostAsJsonAsync("/api/hooks/harbourline/chat/messages", new { text = "Do you do rentals?" }));

        var list = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations?search={Uri.EscapeDataString(name)}");
        var row = list.GetProperty("items")[0];
        Assert.Equal("WebChat", row.GetProperty("lastChannel").GetString());
        var reply = await Json(await AsAdmin.PostAsJsonAsync(
            $"/api/crm/w/harbourline/inbox/conversations/{row.GetProperty("id").GetString()}/reply",
            new { channel = "WebChat", body = "We do: three flats this month." }));
        Assert.Equal("Allowed", reply.GetProperty("verdict").GetString());

        var lines = (await Json(chat, "/api/hooks/harbourline/chat/messages")).EnumerateArray().ToList();
        Assert.Equal(new[] { "visitor", "team" }, lines.Select(l => l.GetProperty("from").GetString()).ToArray());
        var view = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations/{row.GetProperty("id").GetString()}");
        Assert.Equal("Delivered", view.GetProperty("messages").EnumerateArray().Last().GetProperty("status").GetString());

        var stranger = factory.CreateClient();
        stranger.DefaultRequestHeaders.Add("X-Chat-Session", "wcs_not-a-real-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/api/hooks/harbourline/chat/messages")).StatusCode);
    }

    [Fact]
    public async Task A_seat_sees_a_new_thread_once_it_is_assigned_and_a_viewer_cannot_reply()
    {
        var inbound = await Inbound(new { channel = "Sms", account = await Address("harbourline", "Sms"), from = Phone(),
            body = "Hello?", externalId = $"SM{Guid.NewGuid():N}" });
        var conversation = inbound.GetProperty("conversationId").GetString();
        var ben = factory.As(Ben, "Agent");
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"/api/crm/w/harbourline/inbox/conversations/{conversation}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PutAsJsonAsync(
            $"/api/crm/w/harbourline/inbox/conversations/{conversation}/assignee", new { memberId = (Guid?)null })).StatusCode);

        var members = (await Json(AsAdmin, "/api/crm/w/harbourline/members")).EnumerateArray();
        var benId = members.First(m => m.GetProperty("email").GetString() == Ben).GetProperty("id").GetString();
        await Ok(AsAdmin.PutAsJsonAsync($"/api/crm/w/harbourline/inbox/conversations/{conversation}/assignee", new { memberId = benId }));
        Assert.True((await ben.GetAsync($"/api/crm/w/harbourline/inbox/conversations/{conversation}")).IsSuccessStatusCode);

        var vera = factory.As(Vera, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsJsonAsync(
            $"/api/crm/w/harbourline/inbox/conversations/{conversation}/reply", new { channel = "Sms", body = "Hi" })).StatusCode);
    }

    [Fact]
    public async Task Only_a_manager_can_simulate_and_change_channels()
    {
        var ben = factory.As(Ben, "Agent");
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PostAsJsonAsync("/api/crm/w/harbourline/inbox/simulate",
            new { channel = "Email", from = Email(), text = "Hi" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PutAsJsonAsync("/api/crm/w/harbourline/inbox/channels/WebChat",
            new { address = "new" })).StatusCode);

        var email = Email();
        var sim = await Json(await AsAdmin.PostAsJsonAsync("/api/crm/w/harbourline/inbox/simulate",
            new { channel = "Email", from = email, name = "Sim Ulated", subject = "Garden flat", text = "Is it still on the market?" }));
        Assert.Equal("Added", sim.GetProperty("outcome").GetString());
        var view = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations/{sim.GetProperty("conversationId").GetString()}");
        Assert.Equal("Garden flat — Is it still on the market?", view.GetProperty("conversation").GetProperty("lastPreview").GetString());
        Assert.Equal(email, view.GetProperty("contact").GetProperty("email").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PutAsJsonAsync("/api/crm/w/northpaw/inbox/channels/Email",
            new { address = "harbourline@growthdesk.local" })).StatusCode);   // Harbourline's mailbox
    }

    [Fact]
    public async Task The_day6_upgrade_gave_each_workspace_its_channels_and_demo_threads()
    {
        var falcon = (await Json(AsAdmin, "/api/crm/w/falcon/inbox/channels")).EnumerateArray()
            .Select(c => c.GetProperty("channel").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "Email", "WhatsApp", "Telegram", "WebChat" }, falcon);

        var all = await Json(AsAdmin, "/api/crm/w/harbourline/inbox/conversations?status=all&search=Olivia");
        Assert.Contains(all.GetProperty("items").EnumerateArray(), r => r.GetProperty("contactName").GetString() == "Olivia Grant");
    }

    [Fact]
    public async Task The_list_filters_by_stage_and_urgency_and_says_why()
    {
        var phone = Phone();
        var contactId = await NewContact("harbourline", phone);
        var created = await AsAdmin.PostAsJsonAsync("/api/crm/w/harbourline/leads", new { contactId, title = "Day 7 filter test" });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var lead = await created.Content.ReadFromJsonAsync<JsonElement>();   // the new LeadRow
        var stageId = lead.GetProperty("stageId").GetString()!;
        var hot = lead.GetProperty("temperature").GetString() == "Hot";

        var result = await Inbound(new
        {
            channel = "Sms", account = await Address("harbourline", "Sms"), from = phone, body = "Can I view it on Saturday?",
            externalId = $"SM{Guid.NewGuid():N}",
        });
        var conversationId = result.GetProperty("conversationId").GetString();

        var byStage = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations?stageId={stageId}&search={Uri.EscapeDataString(phone)}");
        var row = Assert.Single(byStage.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(conversationId, row.GetProperty("id").GetString());
        Assert.Equal(stageId, row.GetProperty("stageId").GetString());
        Assert.Equal(lead.GetProperty("stageName").GetString(), row.GetProperty("stageName").GetString());

        // Just written and waiting: Normal, or High at once for a hot lead. Never Low.
        var expected = hot ? "High" : "Normal";
        Assert.Equal(expected, row.GetProperty("urgency").GetString());
        Assert.Contains("min", row.GetProperty("urgencyReason").GetString());
        var inBucket = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations?urgency={expected}&search={Uri.EscapeDataString(phone)}");
        Assert.Equal(1, inBucket.GetProperty("total").GetInt32());
        var low = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations?urgency=low&search={Uri.EscapeDataString(phone)}");
        Assert.Equal(0, low.GetProperty("total").GetInt32());

        // A reply from the team makes it Low (answered).
        var reply = await AsAdmin.PostAsJsonAsync($"/api/crm/w/harbourline/inbox/conversations/{conversationId}/reply",
            new { channel = "Sms", body = "Yes, 11am works." });
        Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync());
        var after = await Json(AsAdmin, $"/api/crm/w/harbourline/inbox/conversations?urgency=low&search={Uri.EscapeDataString(phone)}");
        Assert.Equal("Answered", Assert.Single(after.GetProperty("items").EnumerateArray().ToList()).GetProperty("urgencyReason").GetString());

        var bad = await AsAdmin.GetAsync("/api/crm/w/harbourline/inbox/conversations?urgency=urgent");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    // ---- helpers ----

    private HttpClient Internal()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Key", CrmFactory.InternalKey);
        return client;
    }

    private async Task<JsonElement> Inbound(object body) => await Json(await Internal().PostAsJsonAsync("/internal/inbox/inbound", body));

    private async Task<string> Address(string ws, string channel) =>
        (await Json(AsAdmin, $"/api/crm/w/{ws}/inbox/channels")).EnumerateArray()
            .First(c => c.GetProperty("channel").GetString() == channel).GetProperty("address").GetString()!;

    private async Task<string> NewContact(string ws, string phone)
    {
        var res = await AsAdmin.PostAsJsonAsync($"/api/crm/w/{ws}/contacts",
            new { firstName = "Day6", lastName = "Test", email = Email(), phone });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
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

    private static string Email() => $"day6-{Guid.NewGuid():N}@example.com";

    /// A UK mobile in E.164 that no seed contact uses (the seed has +447700900xxx).
    // nine random digits (15 in all, the most E.164 allows): earlier runs' contacts stay in the test database,
    // so a smaller range starts to repeat numbers after a few runs
    private static string Phone() => $"+447700{Random.Shared.NextInt64(100_000_000, 1_000_000_000)}";
}
