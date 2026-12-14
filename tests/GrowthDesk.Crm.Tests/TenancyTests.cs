using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// The seed data is the fixture: Ben is a seat in Harbourline and Falcon, Cara a seat in Harbourline and Northpaw,
/// Ava (Admin) manages all three, Vera (Viewer) can read all three. All CRM test classes share one host
/// through the "crm" collection, so the seed runs once and the classes never run side by side.
[Collection(CrmCollection.Name)]
public sealed class TenancyTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test",
        Cara = "cara@growthdesk.test", Vera = "viewer@growthdesk.test";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private HttpClient AsBen => factory.As(Ben, "Agent");
    private HttpClient AsCara => factory.As(Cara, "Agent");
    private HttpClient AsVera => factory.As(Vera, "Viewer");

    [Fact]
    public async Task No_token_is_refused()
    {
        var res = await factory.CreateClient().GetAsync("/api/crm/workspaces");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Workspace_list_shows_only_memberships()
    {
        Assert.Equal(new[] { "falcon", "harbourline", "northpaw" }, await Slugs(AsAdmin));
        Assert.Equal(new[] { "falcon", "harbourline" }, await Slugs(AsBen));
        Assert.Equal(new[] { "harbourline", "northpaw" }, await Slugs(AsCara));
    }

    [Theory]
    [InlineData(Ben, "northpaw")]
    [InlineData(Cara, "falcon")]
    [InlineData(Ben, "no-such-workspace")]
    public async Task Non_member_gets_404_not_403(string email, string slug)
    {
        var res = await factory.As(email, "Agent").GetAsync($"/api/crm/w/{slug}/leads");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Seat_sees_only_its_own_leads()
    {
        var benInfo = await Json(AsBen, "/api/crm/w/harbourline");
        var benId = benInfo.GetProperty("memberId").GetString();
        var benLeads = (await Json(AsBen, "/api/crm/w/harbourline/leads")).EnumerateArray().ToList();
        var allLeads = (await Json(AsAdmin, "/api/crm/w/harbourline/leads")).EnumerateArray().ToList();

        Assert.NotEmpty(benLeads);
        Assert.All(benLeads, l => Assert.Equal(benId, l.GetProperty("assignedMemberId").GetString()));
        Assert.True(allLeads.Count > benLeads.Count);

        // Cara's lead is invisible to Ben even by id
        var carasLead = allLeads.First(l => l.GetProperty("assignedName").GetString() == "Cara Seat").GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await AsBen.GetAsync($"/api/crm/w/harbourline/leads/{carasLead}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AsCara.GetAsync($"/api/crm/w/harbourline/leads/{carasLead}")).StatusCode);
    }

    [Fact]
    public async Task Seat_sees_only_contacts_it_owns_or_has_leads_for()
    {
        var benContacts = (await Json(AsBen, "/api/crm/w/harbourline/contacts?pageSize=100")).GetProperty("total").GetInt32();
        var allContacts = (await Json(AsAdmin, "/api/crm/w/harbourline/contacts?pageSize=100")).GetProperty("total").GetInt32();
        Assert.InRange(benContacts, 1, allContacts - 1);
    }

    [Fact]
    public async Task Ids_from_another_workspace_are_not_found()
    {
        var falconLead = (await Json(AsAdmin, "/api/crm/w/falcon/leads")).EnumerateArray().First().GetProperty("id").GetString();
        var res = await AsAdmin.GetAsync($"/api/crm/w/harbourline/leads/{falconLead}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Viewer_can_read_but_not_write()
    {
        Assert.Equal(HttpStatusCode.OK, (await AsVera.GetAsync("/api/crm/w/northpaw/contacts")).StatusCode);
        var res = await AsVera.PostAsJsonAsync("/api/crm/w/northpaw/contacts",
            new { firstName = "Should", lastName = "Fail", email = $"viewer-{Guid.NewGuid():N}@example.com" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Seat_cannot_assign_or_change_pipelines()
    {
        var lead = (await Json(AsBen, "/api/crm/w/harbourline/leads")).EnumerateArray().First().GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await AsBen.PostAsJsonAsync($"/api/crm/w/harbourline/leads/{lead}/assign", new { memberId = (Guid?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await AsBen.PostAsJsonAsync("/api/crm/w/harbourline/pipelines", new { name = "Nope" })).StatusCode);
    }

    [Fact]
    public async Task Seat_creates_a_contact_and_lead_that_are_its_own()
    {
        var email = $"seat-{Guid.NewGuid():N}@example.com";
        var contact = await AsCara.PostAsJsonAsync("/api/crm/w/northpaw/contacts", new { firstName = "Test", lastName = "Stockist", email });
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        var contactId = (await contact.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var lead = await AsCara.PostAsJsonAsync("/api/crm/w/northpaw/leads", new { contactId, title = "Test order", value = 120 });
        Assert.Equal(HttpStatusCode.Created, lead.StatusCode);
        var body = await lead.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Cara Seat", body.GetProperty("assignedName").GetString());
        Assert.Equal("New stockist lead", body.GetProperty("stageName").GetString());

        Assert.Equal(HttpStatusCode.OK, (await AsCara.GetAsync($"/api/crm/w/northpaw/contacts/{contactId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await AsAdmin.PostAsJsonAsync("/api/crm/w/northpaw/contacts", new { firstName = "Dup", email })).StatusCode);
    }

    [Fact]
    public async Task Moving_a_lead_records_history_and_rejects_other_pipelines_stages()
    {
        var pipelines = (await Json(AsAdmin, "/api/crm/w/falcon/pipelines")).EnumerateArray().ToList();
        var registrations = pipelines.Single(p => p.GetProperty("name").GetString() == "Registrations");
        var renewals = pipelines.Single(p => p.GetProperty("name").GetString() == "Renewals");
        var trialAttended = registrations.GetProperty("stages").EnumerateArray()
            .Single(s => s.GetProperty("name").GetString() == "Trial attended").GetProperty("id").GetString();
        var renewed = renewals.GetProperty("stages").EnumerateArray().First().GetProperty("id").GetString();

        var contactId = (await Json(AsAdmin, "/api/crm/w/falcon/contacts?pageSize=1")).GetProperty("items")[0].GetProperty("id").GetString();
        var created = await AsAdmin.PostAsJsonAsync("/api/crm/w/falcon/leads", new { contactId, title = $"Move test {Guid.NewGuid():N}" });
        var leadId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var wrong = await AsAdmin.PostAsJsonAsync($"/api/crm/w/falcon/leads/{leadId}/move", new { stageId = renewed });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var moved = await AsAdmin.PostAsJsonAsync($"/api/crm/w/falcon/leads/{leadId}/move", new { stageId = trialAttended });
        moved.EnsureSuccessStatusCode();
        var detail = await moved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Trial attended", detail.GetProperty("lead").GetProperty("stageName").GetString());
        Assert.Equal(2, detail.GetProperty("history").GetArrayLength());
    }

    [Fact]
    public async Task A_stage_with_leads_cannot_be_deleted()
    {
        var lead = (await Json(AsAdmin, "/api/crm/w/harbourline/leads")).EnumerateArray().First();
        var res = await AsAdmin.DeleteAsync($"/api/crm/w/harbourline/stages/{lead.GetProperty("stageId").GetString()}");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task Database_refuses_to_save_a_row_into_another_workspace()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        var access = scope.ServiceProvider.GetRequiredService<WorkspaceAccess>();
        var harbourline = await db.Workspaces.SingleAsync(w => w.Slug == "harbourline");
        var falcon = await db.Workspaces.SingleAsync(w => w.Slug == "falcon");

        access.Set(harbourline, null, MemberRole.Manager);
        Assert.Empty(await db.Contacts.Where(c => c.WorkspaceId == falcon.Id).ToListAsync());   // filter hides falcon

        db.Contacts.Add(new Contact { WorkspaceId = falcon.Id, FirstName = "Sneaky", Email = "sneaky@example.com" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    private static async Task<JsonElement> Json(HttpClient client, string path)
    {
        var res = await client.GetAsync(path);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<List<string>> Slugs(HttpClient client) =>
        (await Json(client, "/api/crm/workspaces")).EnumerateArray()
            .Select(w => w.GetProperty("slug").GetString()!).Order().ToList();
}
