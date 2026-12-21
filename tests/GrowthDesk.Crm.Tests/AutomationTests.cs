using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GrowthDesk.Crm.Tests;

/// Day 23 against the real database: the automations page lists the three flows and the API sources, and only a manager
/// sends a test, which reaches the access provider marked as a sample.
[Collection(CrmCollection.Name)]
public sealed class AutomationTests(CrmFactory factory)
{
    private const string Ws = "/api/crm/w/northpaw";

    [Fact]
    public async Task The_flows_are_listed_and_only_a_manager_sends_a_test()
    {
        var vera = factory.As("viewer@growthdesk.test", "Viewer");
        var admin = factory.As("admin@growthdesk.test", "Admin");

        var page = await Json(await vera.GetAsync($"{Ws}/automations"));
        Assert.EndsWith("/api/hooks/northpaw", page.GetProperty("hookUrl").GetString());
        Assert.Equal("X-GrowthDesk-Key", page.GetProperty("keyHeader").GetString());
        Assert.Equal(new[] { "intake", "journey", "access" }, page.GetProperty("flows").EnumerateArray().Select(f => f.GetProperty("key").GetString()));

        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsJsonAsync($"{Ws}/automations/test", new { flow = "access" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"{Ws}/automations/test", new { flow = "nothing" })).StatusCode);

        var before = factory.Access.Changes.Count;
        var sent = await Json(await admin.PostAsJsonAsync($"{Ws}/automations/test", new { flow = "access" }));
        Assert.Equal(("access", "Synced"), (sent.GetProperty("flow").GetString(), sent.GetProperty("outcome").GetString()));
        var change = factory.Access.Changes.Skip(before).Single(c => c.Offer == "Test offer");
        Assert.True(change.Sample);
        Assert.Equal(("access.granted", "northpaw"), (change.Event, change.Workspace));

        var journey = await Json(await admin.PostAsJsonAsync($"{Ws}/automations/test", new { flow = "Journey" }));
        Assert.Equal("journey", journey.GetProperty("flow").GetString());
        Assert.Contains(journey.GetProperty("outcome").GetString(), new[] { "Notified", "Skipped", "Failed" });
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}
