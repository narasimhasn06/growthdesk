using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 30: notes, drafts written in Claude, and what the CRM lets a call from Claude do. The MCP server has the same list of
/// writes; these tests show that the CRM doesn't rely on it.
[Collection(CrmCollection.Name)]
public sealed class ConnectorTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";

    private static WebApplicationFactory<Program>? host;
    private WebApplicationFactory<Program> AiHost => host ??= factory.WithWebHostBuilder(b =>
        b.ConfigureTestServices(s => s.AddSingleton<IChatClient>(new ScriptedChatClient(answer: p =>
            p.Contains("Tuesday at 3") && ScriptedChatClient.IsCheck(p)
                ? """{"problems":[{"part":"reply","quote":"Tuesday at 3","why":"No time was agreed."}]}"""
                : ScriptedChatClient.Default(p)))));

    private HttpClient Ava => factory.As(Admin, "Admin");
    private HttpClient Claude => factory.AsClaude(Admin, "Admin", "harbourline", "write");

    // ---- notes ----

    [Fact]
    public async Task Notes_are_kept_newest_first_and_only_a_manager_takes_one_away()
    {
        var id = await ContactAsync();
        var first = await Json(await Ava.PostAsJsonAsync($"{Ws}/contacts/{id}/notes", new { body = "  Prefers email.  " }));
        await Json(await Claude.PostAsJsonAsync($"{Ws}/contacts/{id}/notes", new { body = "Asked about fees." }));
        var notes = (await Json(Ava, $"{Ws}/contacts/{id}/notes")).EnumerateArray().ToList();
        Assert.Equal(["Asked about fees.", "Prefers email."], notes.Select(n => n.GetProperty("body").GetString()));
        Assert.Equal([$"{Admin} (Claude)", Admin], notes.Select(n => n.GetProperty("by").GetString()));

        var path = $"{Ws}/contacts/{id}/notes/{first.GetProperty("id").GetString()}";
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Claude.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Ava.DeleteAsync(path)).StatusCode);
        Assert.Single((await Json(Ava, $"{Ws}/contacts/{id}/notes")).EnumerateArray());
    }

    [Fact]
    public async Task Notes_follow_the_contacts_rules()
    {
        var id = await ContactAsync();   // Ava's own, so Ben, a seat, doesn't see it
        Assert.Equal(HttpStatusCode.NotFound, (await factory.As(Ben, "Agent").GetAsync($"{Ws}/contacts/{id}/notes")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await factory.As(Ben, "Agent").PostAsJsonAsync($"{Ws}/contacts/{id}/notes", new { body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.As(Vera, "Viewer").PostAsJsonAsync($"{Ws}/contacts/{id}/notes", new { body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Ava.GetAsync($"/api/crm/w/northpaw/contacts/{id}/notes")).StatusCode);
        foreach (var body in new[] { "", "   ", new string('x', 2001) })
            Assert.Equal(HttpStatusCode.BadRequest, (await Ava.PostAsJsonAsync($"{Ws}/contacts/{id}/notes", new { body })).StatusCode);
    }

    // ---- what a call from Claude may do ----

    [Fact]
    public async Task Claude_stays_in_the_workspace_it_was_connected_to()
    {
        Assert.Equal(HttpStatusCode.OK, (await Claude.GetAsync($"{Ws}/contacts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Claude.GetAsync("/api/crm/w/northpaw/contacts")).StatusCode);
        var only = Assert.Single((await Json(Claude, "/api/crm/workspaces")).EnumerateArray());
        Assert.Equal("harbourline", only.GetProperty("slug").GetString());
    }

    [Fact]
    public async Task Claude_can_send_approve_and_change_nothing_else_even_for_an_admin()
    {
        var id = await ContactAsync();
        var conversation = (await Json(await Ava.PostAsync($"{Ws}/contacts/{id}/conversation", null))).GetProperty("conversationId").GetString();
        var draft = (await DraftAsync(factory.CreateClient(), id, "Hello there.", "Email")).GetProperty("draft").GetProperty("id").GetString();
        (HttpMethod, string)[] closed =
        [
            (HttpMethod.Post, $"/ai/drafts/{draft}/approve"), (HttpMethod.Post, $"/ai/drafts/{draft}/reject"),
            (HttpMethod.Post, $"/inbox/conversations/{conversation}/reply"), (HttpMethod.Post, $"/contacts/{id}/messages"),
            (HttpMethod.Post, $"/contacts/{id}/consent"), (HttpMethod.Post, $"/contacts/{id}/opt-out"),
            (HttpMethod.Put, $"/contacts/{id}"), (HttpMethod.Post, "/contacts"), (HttpMethod.Post, "/leads"),
            (HttpMethod.Put, "/settings"), (HttpMethod.Post, "/members"), (HttpMethod.Post, "/agents/notice"), (HttpMethod.Put, "/ai"),
        ];
        foreach (var (method, path) in closed)
        {
            var res = await Claude.SendAsync(new HttpRequestMessage(method, Ws + path) { Content = JsonContent.Create(new { }) });
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {(int)res.StatusCode}");
            Assert.Contains("A person does it", await res.Content.ReadAsStringAsync());
        }
        Assert.Equal("Pending", (await WaitingAsync(id)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_read_only_connection_reads_and_no_more()
    {
        var id = await ContactAsync();
        var lead = await LeadAsync(id);
        var reader = factory.AsClaude(Admin, "Admin", "harbourline", "read");
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Ws}/contacts/{id}")).StatusCode);
        foreach (var path in new[] { $"/contacts/{id}/notes", $"/contacts/{id}/drafts", $"/leads/{lead.GetProperty("id").GetString()}/move" })
        {
            var res = await reader.PostAsJsonAsync(Ws + path, new { });
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.Contains("may only read", await res.Content.ReadAsStringAsync());
        }
        var viewer = factory.AsClaude(Vera, "Viewer", "harbourline", "write");   // the role still counts
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"{Ws}/contacts/{id}/notes", new { body = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_move_by_Claude_shows_in_the_leads_history_and_the_audit_log()
    {
        var lead = await LeadAsync(await ContactAsync());
        var id = lead.GetProperty("id").GetString();
        var pipeline = (await Json(Claude, $"{Ws}/pipelines")).EnumerateArray().Single(p => p.GetProperty("id").GetString() == lead.GetProperty("pipelineId").GetString());
        var last = pipeline.GetProperty("stages").EnumerateArray().Last();
        var moved = await Json(await Claude.PostAsJsonAsync($"{Ws}/leads/{id}/move", new { stageId = last.GetProperty("id").GetString() }));
        Assert.Equal(last.GetProperty("name").GetString(), moved.GetProperty("lead").GetProperty("stageName").GetString());
        Assert.Equal($"{Admin} (Claude)", moved.GetProperty("history")[0].GetProperty("by").GetString());
        var entry = (await Json(Ava, $"{Ws}/audit")).EnumerateArray().First(a => a.GetProperty("entityId").GetString() == id);
        Assert.StartsWith("ws=harbourline; via=Claude;", entry.GetProperty("details").GetString());
    }

    // ---- drafts ----

    [Fact]
    public async Task A_draft_waits_in_the_queue_replaces_the_one_before_and_isnt_the_inbox_AIs()
    {
        var id = await ContactAsync();
        var before = (await Json(Ava, $"{Ws}/agents/outcomes")).GetProperty("replies").ToString();
        var noChannel = await Claude.PostAsJsonAsync($"{Ws}/contacts/{id}/drafts", new { body = "Hello" });
        Assert.Contains("say which channel", await noChannel.Content.ReadAsStringAsync());

        await DraftAsync(factory.CreateClient(), id, "First version.", "Email");
        var second = await DraftAsync(factory.CreateClient(), id, "Second version.", "Email", "Your valuation");
        Assert.Equal(1, second.GetProperty("replaced").GetInt32());
        var waiting = await WaitingAsync(id);
        Assert.Equal(("Second version.", "Your valuation", $"{Admin} (Claude)"),
            (waiting.GetProperty("body").GetString(), waiting.GetProperty("subject").GetString(), waiting.GetProperty("model").GetString()));
        Assert.Equal(before, (await Json(Ava, $"{Ws}/agents/outcomes")).GetProperty("replies").ToString());

        var sent = await Json(await Ava.PostAsJsonAsync($"{Ws}/ai/drafts/{waiting.GetProperty("id").GetString()}/approve", new { }));
        Assert.Equal("Approved", sent.GetProperty("draft").GetProperty("status").GetString());
        Assert.Equal("Your valuation", sent.GetProperty("reply").GetProperty("message").GetProperty("subject").GetString());
    }

    [Fact]
    public async Task A_channel_without_consent_and_an_opted_out_contact_are_refused_with_the_reason()
    {
        var id = await ContactAsync();
        var sms = await Claude.PostAsJsonAsync($"{Ws}/contacts/{id}/drafts", new { body = "Hello", channel = "WhatsApp" });
        Assert.Equal(HttpStatusCode.Conflict, sms.StatusCode);
        Assert.Contains("WhatsApp can't be used", await sms.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Claude.PostAsJsonAsync($"{Ws}/contacts/{id}/drafts", new { body = "", channel = "Email" })).StatusCode);
        await Db(db => db.Contacts.IgnoreQueryFilters().Where(c => c.Id == Guid.Parse(id)).ExecuteUpdateAsync(u => u.SetProperty(c => c.OptedOutAt, DateTime.UtcNow)));
        var after = await Claude.PostAsJsonAsync($"{Ws}/contacts/{id}/drafts", new { body = "Hello", channel = "Email" });
        Assert.Contains("opted out", await after.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_checker_leaves_a_remark_and_holds_nothing_back()
    {
        var phone = $"+4477009{Random.Shared.Next(10000, 99999)}";
        var inbound = await Json(await Ava.PostAsJsonAsync($"{Ws}/inbox/simulate", new { channel = "Sms", from = phone, name = "Rema Day30", text = "Can I come on Tuesday?" }));
        var id = inbound.GetProperty("contactId").GetString()!;
        var ai = AiHost.CreateClient();
        var odd = (await DraftAsync(ai, id, "Come by on Tuesday at 3.")).GetProperty("draft");
        Assert.Equal(("Pending", "Sms", "The checker asks you to look: No time was agreed."),
            (odd.GetProperty("status").GetString(), odd.GetProperty("channel").GetString(), odd.GetProperty("checkNote").GetString()));
        Assert.Equal("Passed", (await DraftAsync(ai, id, "Would Tuesday suit you?")).GetProperty("draft").GetProperty("check").GetString());
        var unknown = (await DraftAsync(ai, await ContactAsync(), "Hello.", "Email")).GetProperty("draft");
        Assert.Contains("no conversation yet", unknown.GetProperty("checkNote").GetString());
    }

    // ---- helpers ----

    private async Task<string> ContactAsync()
    {
        var tag = Guid.NewGuid().ToString("N")[..12];
        var c = await Json(await Ava.PostAsJsonAsync($"{Ws}/contacts", new { firstName = "Noor", lastName = $"Day30 {tag}", email = $"day30-{tag}@example.com",
            phone = $"+4477009{Random.Shared.Next(10000, 99999)}" }));
        var id = c.GetProperty("id").GetString()!;
        await Json(await Ava.PostAsJsonAsync($"{Ws}/contacts/{id}/consent", new { channels = new[] { "Email" }, source = "Test", evidence = "Said yes" }));
        return id;
    }

    private async Task<JsonElement> LeadAsync(string contactId) =>
        await Json(await Ava.PostAsJsonAsync($"{Ws}/leads", new { contactId, title = "Sell 4 Mill Lane", value = 450000 }));

    private static async Task<JsonElement> DraftAsync(HttpClient client, string contactId, string body, string? channel = null, string? subject = null)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CrmFactory.ClaudeToken(Admin, "Admin", "harbourline", "write"));
        return await Json(await client.PostAsJsonAsync($"{Ws}/contacts/{contactId}/drafts", new { body, channel, subject }));
    }

    private async Task<JsonElement> WaitingAsync(string contactId)
    {
        var id = (await Json(Ava, $"{Ws}/contacts/{contactId}/conversation")).GetProperty("conversationId").GetString();
        return (await Json(Ava, $"{Ws}/inbox/conversations/{id}")).GetProperty("ai").GetProperty("draft");
    }

    private async Task<T> Db<T>(Func<CrmDb, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<CrmDb>());
    }

    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
}
