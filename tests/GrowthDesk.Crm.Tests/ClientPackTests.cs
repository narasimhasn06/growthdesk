using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.ClientPacks;

namespace GrowthDesk.Crm.Tests;

/// Day 37 against the real database: a pack from the first answer to the last tick, who may do what, and two people at once.
[Collection(CrmCollection.Name)]
public sealed class ClientPackTests(CrmFactory factory)
{
    private const string Harbour = "/api/crm/w/harbourline/client-packs", Paw = "/api/crm/w/northpaw/client-packs", Falcon = "/api/crm/w/falcon/client-packs";
    private HttpClient AsAdmin => factory.As("admin@growthdesk.test", "Admin");
    private HttpClient AsBen => factory.As("agent@growthdesk.test", "Agent");
    private HttpClient AsVera => factory.As("viewer@growthdesk.test", "Viewer");

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static string Str(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
    private static string Id(JsonElement view) => Str(view.GetProperty("pack"), "id");
    private static JsonElement Item(JsonElement view, string key) => view.GetProperty("checklist").EnumerateArray().Single(i => Str(i, "key") == key);
    private static JsonElement Stack(JsonElement view, string key) => view.GetProperty("stacks").EnumerateArray().Single(s => Str(s, "key") == key);
    private async Task<JsonElement> New(string client = "Test client") => await Json(await AsBen.PostAsJsonAsync(Harbour, new { client }));

    private static readonly Dictionary<string, string> Answers = new()
    {
        ["country"] = "GB", ["crm"] = "none", ["needs"] = "inbox,sms", ["runs"] = "300", ["steps"] = "2", ["sms"] = "100", ["hosting"] = "any", ["keeper"] = "nobody",
    };

    [Theory]
    [InlineData(Harbour, "Maple & Rowe", "own")]
    [InlineData(Paw, "Fern & Fetch", "make")]
    [InlineData(Falcon, "Pearl Swim", null)]
    public async Task Each_demo_business_has_a_sample_and_the_choice_in_it_agrees_with_the_rules(string url, string client, string? chosen)
    {
        var row = (await Json(await AsVera.GetAsync(url))).EnumerateArray().Single(p => p.GetProperty("sample").GetBoolean());
        Assert.StartsWith(client, Str(row, "client"));
        var view = await Json(await AsVera.GetAsync($"{url}/{Str(row, "id")}"));
        Assert.Empty(view.GetProperty("missing").EnumerateArray());
        if (chosen is null) Assert.Equal(JsonValueKind.Null, view.GetProperty("choice").ValueKind);
        else Assert.Equal((chosen, chosen), (Str(view.GetProperty("choice"), "stack"), Str(view, "recommended")));
        foreach (var (key, value) in view.GetProperty("answers").EnumerateObject().Select(a => (a.Name, a.Value.GetString()))) Assert.Null(PackQuestions.Problem(key, value));
    }

    [Fact]
    public async Task A_pack_goes_from_answers_to_a_choice_and_ticks()
    {
        var view = await New();
        var url = $"{Harbour}/{Id(view)}";
        Assert.Equal((JsonValueKind.Null, 6), (view.GetProperty("recommended").ValueKind, view.GetProperty("missing").GetArrayLength()));

        view = await Json(await AsBen.PutAsJsonAsync(url, new { version = 1, client = "Test client", answers = Answers, hours = 20, hourUsd = 25.5 }));
        Assert.Equal((2, "gohighlevel"), (view.GetProperty("version").GetInt32(), Str(view, "recommended")));
        Assert.Equal(97 + 5.6m, Stack(view, "gohighlevel").GetProperty("cost").GetProperty("total").GetDecimal());
        Assert.Contains(view.GetProperty("checklist").EnumerateArray(), i => Str(i, "key") == "sms");

        view = await Json(await AsBen.PostAsJsonAsync($"{url}/choice", new { version = 2, stack = "make", why = "They know it already." }));
        Assert.Equal(("make", "They know it already.", "Ben Agent"), (Str(view.GetProperty("choice"), "stack"), Str(view.GetProperty("choice"), "why"), Str(view.GetProperty("choice"), "by")));
        Assert.DoesNotContain(view.GetProperty("checklist").EnumerateArray(), i => Str(i, "key") == "backup");   // no server of their own

        view = await Json(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "Done", note = "At their registrar" }));
        Assert.Equal(("Done", "At their registrar"), (Str(Item(view, "domain"), "state"), Str(Item(view, "domain"), "note")));
        view = await Json(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "NotNeeded", note = "No website" }));
        Assert.Equal("NotNeeded", Str(Item(view, "domain"), "state"));
        view = await Json(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "Open" }));
        Assert.Equal(("Open", 0), (Str(Item(view, "domain"), "state"), view.GetProperty("pack").GetProperty("done").GetInt32()));
    }

    [Fact]
    public async Task Wrong_answers_and_secrets_are_refused_and_nothing_is_stored()
    {
        var url = $"{Harbour}/{Id(await New())}";
        async Task<string> Refused(HttpResponseMessage r) { Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); return await r.Content.ReadAsStringAsync(); }
        Assert.Contains("whole number", await Refused(await AsBen.PutAsJsonAsync(url, new { version = 1, client = "Test", answers = new { runs = "many" } })));
        Assert.Contains("doesn't exist", (await Refused(await AsBen.PutAsJsonAsync(url, new { version = 1, client = "Test", answers = new { shoe = "42" } }))).Replace("\\u0027", "'"));
        Assert.Contains("key or a password", await Refused(await AsBen.PutAsJsonAsync(url, new { version = 1, client = "Test", answers = new { tools = "Brevo xkeysib-abcdef0123456789" } })));
        Assert.Contains("key or a password", await Refused(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "key-list", state = "Done", note = "password: Sommer2026!" })));
        await Refused(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "NotNeeded" }));
        await Refused(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "shoe", state = "Done" }));
        await Refused(await AsBen.PostAsJsonAsync($"{url}/choice", new { version = 1, stack = "abacus", why = "Cheap" }));
        await Refused(await AsBen.PostAsJsonAsync(Harbour, new { client = " " }));
        var view = await Json(await AsBen.GetAsync(url));
        Assert.Equal((1, 0), (view.GetProperty("version").GetInt32(), view.GetProperty("answers").EnumerateObject().Count()));
    }

    [Fact]
    public async Task Two_people_at_once_dont_overwrite_each_other()
    {
        var url = $"{Harbour}/{Id(await New())}";
        var saves = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => AsBen.PutAsJsonAsync(url, new { version = 1, client = $"Client {i}", answers = Answers })));
        Assert.Single(saves, s => s.StatusCode == HttpStatusCode.OK);
        Assert.Equal(3, saves.Count(s => s.StatusCode == HttpStatusCode.Conflict));
        var ticks = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "Done", note = $"Note {i}" })));
        Assert.All(ticks, t => Assert.Equal(HttpStatusCode.OK, t.StatusCode));
        Assert.Equal(1, (await Json(await AsBen.GetAsync(url))).GetProperty("pack").GetProperty("done").GetInt32());
    }

    [Fact]
    public async Task Vera_and_Claude_read_and_only_a_manager_deletes()
    {
        var url = $"{Harbour}/{Id(await New())}";
        var claude = factory.AsClaude("admin@growthdesk.test", "Admin", "harbourline", "write");
        foreach (var reader in new[] { AsVera, claude })
        {
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Harbour, new { client = "Mine" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(url, new { version = 1, client = "Mine" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{url}/choice", new { version = 1, stack = "make", why = "Mine" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "Done" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync(url)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await AsBen.DeleteAsync(url)).StatusCode);
        await Json(await AsBen.PostAsJsonAsync($"{url}/ticks", new { item = "domain", state = "Done" }));
        Assert.Equal(HttpStatusCode.NotFound, (await AsAdmin.GetAsync(url.Replace("harbourline", "northpaw"))).StatusCode);   // another business
        Assert.Equal(HttpStatusCode.NoContent, (await AsAdmin.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AsAdmin.GetAsync(url)).StatusCode);
    }
}
