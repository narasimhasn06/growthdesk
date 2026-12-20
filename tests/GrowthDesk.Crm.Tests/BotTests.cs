using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Consent;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 10 menu bot against the real database: Falcon's WhatsApp and Telegram messages get the bot's menu, choices
/// get links and prices, "4" hands the thread to a person, and a person replying (or the thread being handed back)
/// decides when the bot speaks again. Every test uses its own random phone or chat id.
[Collection(CrmCollection.Name)]
public sealed class BotTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task A_new_whatsapp_contact_gets_the_menu_in_arabic_and_it_leaves_through_the_outbox()
    {
        var phone = Phone();
        var r = await WhatsApp(phone, "مرحبا");
        var conversation = r.GetProperty("conversationId").GetString()!;

        var (row, messages) = await Thread(conversation);
        Assert.Equal(("Menu", "ar"), (row.GetProperty("botStage").GetString(), row.GetProperty("botLanguage").GetString()));
        Assert.Equal(0, row.GetProperty("unread").GetInt32());   // the bot answered, nothing for the team to read
        Assert.Equal(2, messages.Count);
        var reply = messages[1];
        Assert.Equal(("Out", "Bot", "Queued"), (reply.GetProperty("direction").GetString(), reply.GetProperty("by").GetString(),
            reply.GetProperty("status").GetString()));
        Assert.Contains("تسجيل جديد", reply.GetProperty("body").GetString());

        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessDueAsync(DateTime.UtcNow.AddSeconds(5), CancellationToken.None);
        (_, messages) = await Thread(conversation);
        Assert.Equal("Sent", messages[1].GetProperty("status").GetString());
        Assert.StartsWith("Dry run", messages[1].GetProperty("detail").GetString());   // no Messaging service in the tests
    }

    [Fact]
    public async Task A_menu_choice_gets_the_price_list_in_the_language_so_far()
    {
        var phone = Phone();
        var conversation = (await WhatsApp(phone, "مرحبا")).GetProperty("conversationId").GetString()!;
        await WhatsApp(phone, "٣");

        var (row, messages) = await Thread(conversation);
        Assert.Equal(4, messages.Count);
        Assert.Contains("درهم", messages[3].GetProperty("body").GetString());
        Assert.Equal("Menu", row.GetProperty("botStage").GetString());
        Assert.False(row.GetProperty("needsHuman").GetBoolean());
    }

    [Fact]
    public async Task Four_hands_the_thread_to_a_person_and_the_bot_then_stays_quiet()
    {
        var phone = Phone();
        var conversation = (await WhatsApp(phone, "Hello")).GetProperty("conversationId").GetString()!;
        await WhatsApp(phone, "4");

        var (row, messages) = await Thread(conversation);
        Assert.Equal("Staff", row.GetProperty("botStage").GetString());
        Assert.True(row.GetProperty("needsHuman").GetBoolean());
        Assert.Contains("passed your chat to our team", messages.Last().GetProperty("body").GetString());

        await WhatsApp(phone, "Hello? Anyone there?");
        (row, messages) = await Thread(conversation);
        Assert.Equal(5, messages.Count);                       // hello, menu, 4, handoff, and the new message: no bot reply
        Assert.Equal("In", messages.Last().GetProperty("direction").GetString());
        Assert.Equal(2, row.GetProperty("unread").GetInt32());   // "4" and this one wait for the team

        // handed back: the next message gets the menu again
        await Ok(AsAdmin.PostAsync($"/api/crm/w/falcon/inbox/conversations/{conversation}/bot", null));
        await WhatsApp(phone, "1");
        (row, messages) = await Thread(conversation);
        Assert.Contains("https://", messages.Last().GetProperty("body").GetString());
        Assert.Equal("Menu", row.GetProperty("botStage").GetString());
    }

    [Fact]
    public async Task A_person_replying_takes_the_thread_from_the_bot()
    {
        var phone = Phone();
        var conversation = (await WhatsApp(phone, "Hi")).GetProperty("conversationId").GetString()!;
        await Ok(AsAdmin.PostAsJsonAsync($"/api/crm/w/falcon/inbox/conversations/{conversation}/reply",
            new { channel = "WhatsApp", body = "Hi! This is Ben from the front desk. How can I help?" }));
        await WhatsApp(phone, "2");

        var (row, messages) = await Thread(conversation);
        Assert.Equal("Staff", row.GetProperty("botStage").GetString());
        Assert.Equal("In", messages.Last().GetProperty("direction").GetString());   // the bot didn't answer "2"
    }

    [Fact]
    public async Task Telegram_start_gets_the_english_menu()
    {
        var chatId = Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();
        var r = await Inbound(new
        {
            channel = "Telegram", account = await Address("falcon", "Telegram"), from = chatId, fromName = "Bot Test",
            body = "/start", externalId = $"{chatId}:1",
        });
        var (row, messages) = await Thread(r.GetProperty("conversationId").GetString()!);
        Assert.Equal("en", row.GetProperty("botLanguage").GetString());
        Assert.Contains("1. New registration", messages.Last().GetProperty("body").GetString());
    }

    [Fact]
    public async Task Stop_gets_no_bot_reply()
    {
        var phone = Phone();
        var r = await WhatsApp(phone, "STOP");
        Assert.True(r.GetProperty("optedOut").GetBoolean());
        var (_, messages) = await Thread(r.GetProperty("conversationId").GetString()!);
        Assert.Single(messages);
    }

    [Fact]
    public async Task Bot_settings_are_for_managers_and_links_must_be_full_addresses()
    {
        var view = await Json(AsAdmin, "/api/crm/w/falcon/bot");
        Assert.True(view.GetProperty("enabled").GetBoolean());
        Assert.StartsWith("https://", view.GetProperty("registrationUrl").GetString());

        var viewer = await factory.As(Vera, "Viewer").PutAsJsonAsync("/api/crm/w/falcon/bot", new { enabled = false });
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        var bad = await AsAdmin.PutAsJsonAsync("/api/crm/w/falcon/bot", new { registrationUrl = "example.com/register" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // Harbourline never switched it on: its own settings say so
        Assert.False((await Json(AsAdmin, "/api/crm/w/harbourline/bot")).GetProperty("enabled").GetBoolean());
    }

    // ---- helpers ----

    private async Task<JsonElement> WhatsApp(string phone, string body) => await Inbound(new
    {
        channel = "WhatsApp", account = await Address("falcon", "WhatsApp"), from = phone, fromName = "Bot Test",
        body, externalId = $"wamid.{Guid.NewGuid():N}",
    });

    private async Task<(JsonElement Row, List<JsonElement> Messages)> Thread(string conversation)
    {
        var view = await Json(AsAdmin, $"/api/crm/w/falcon/inbox/conversations/{conversation}");
        return (view.GetProperty("conversation"), view.GetProperty("messages").EnumerateArray().ToList());
    }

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

    /// A UK mobile in E.164 that no seed contact uses (Falcon's families have UK numbers too).
    // nine random digits (15 in all, the most E.164 allows): earlier runs' contacts stay in the test database,
    // so a smaller range starts to repeat numbers after a few runs
    private static string Phone() => $"+447700{Random.Shared.NextInt64(100_000_000, 1_000_000_000)}";
}
