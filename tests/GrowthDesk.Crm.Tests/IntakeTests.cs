using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace GrowthDesk.Crm.Tests;

/// Day 4 lead intake against the real database. Every test makes its own people (random emails and phones),
/// so the tests pass however many times they run against the same growthdesk_test database.
[Collection(CrmCollection.Name)]
public sealed class IntakeTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Cara = "cara@growthdesk.test",
        Vera = "viewer@growthdesk.test";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");

    [Fact]
    public async Task Hook_needs_the_right_key_for_the_right_workspace()
    {
        var (_, key) = await NewSource("harbourline", "WebForm");
        var anonymous = factory.CreateClient();
        var body = new { email = Email(), firstName = "Key" };

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/hooks/harbourline", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Hook("harbourline", "gdk_wrong", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Hook("northpaw", key, body)).StatusCode);   // another workspace's key
        Assert.Equal(HttpStatusCode.NotFound, (await Hook("no-such-workspace", key, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Hook("harbourline", key, body)).StatusCode);
        // ?key= works for senders that can't set headers
        Assert.Equal(HttpStatusCode.Accepted,
            (await anonymous.PostAsJsonAsync($"/api/hooks/harbourline?key={Uri.EscapeDataString(key)}", new { email = Email() })).StatusCode);
    }

    [Fact]
    public async Task Same_person_twice_merges_into_one_contact_and_one_open_lead()
    {
        var (_, key) = await NewSource("harbourline", "WebForm");
        var email = Email();
        var local = Phone();                                 // 07700 9xxxxx
        var international = "+44" + local[1..].Replace(" ", "");

        var first = await Result(await Hook("harbourline", key,
            new { firstName = "Merge", lastName = "Test", email, phone = local, message = "First enquiry", tags = new[] { "Seller" } }));
        Assert.Equal("Created", first.GetProperty("outcome").GetString());

        // same phone written another way, email in capitals: still the same person
        var second = await Result(await Hook("harbourline", key,
            new { name = "Merge Test", email = email.ToUpperInvariant(), phone = international, message = "Second enquiry", tags = "vip" }));
        Assert.Equal("Merged", second.GetProperty("outcome").GetString());
        Assert.Equal(first.GetProperty("contactId").GetString(), second.GetProperty("contactId").GetString());
        Assert.Equal(first.GetProperty("leadId").GetString(), second.GetProperty("leadId").GetString());

        var contactId = first.GetProperty("contactId").GetString();
        var contact = await Json(AsAdmin, $"/api/crm/w/harbourline/contacts/{contactId}");
        Assert.Equal(international, contact.GetProperty("phone").GetString());
        var tags = contact.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).ToList();
        Assert.Contains("web-form", tags);
        Assert.Contains("seller", tags);
        Assert.Contains("vip", tags);
        Assert.Equal(1, contact.GetProperty("leads").GetArrayLength());

        var lead = await Json(AsAdmin, $"/api/crm/w/harbourline/leads/{first.GetProperty("leadId").GetString()}");
        var notes = lead.GetProperty("notes").GetString();
        Assert.Contains("First enquiry", notes);
        Assert.Contains("Second enquiry", notes);
    }

    [Fact]
    public async Task New_leads_take_turns_between_seats()
    {
        var (_, key) = await NewSource("harbourline", "Api");
        var a = await Result(await Hook("harbourline", key, new { firstName = "Robin", email = Email() }));
        var b = await Result(await Hook("harbourline", key, new { firstName = "Round", email = Email() }));
        var seats = new[] { a.GetProperty("assignedTo").GetString(), b.GetProperty("assignedTo").GetString() };
        Assert.Equal(new[] { "Ben Agent", "Cara Seat" }, seats.Order().ToArray());

        // and each seat can see the lead it was given (the seat filter now includes it)
        var leadA = a.GetProperty("leadId").GetString();
        var owner = a.GetProperty("assignedTo").GetString() == "Ben Agent" ? factory.As(Ben, "Agent") : factory.As(Cara, "Agent");
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/crm/w/harbourline/leads/{leadA}")).StatusCode);
    }

    [Fact]
    public async Task A_retried_delivery_with_the_same_external_id_is_a_duplicate()
    {
        var (_, key) = await NewSource("northpaw", "Zillow");
        var payload = new
        {
            leadId = $"ZL-{Guid.NewGuid():N}", leadType = "Buyer",
            contact = new { name = "Retry Test", email = Email() },   // no fixed phone: a re-run would merge on it
            property = new { address = "1 Test Street", price = 1200 }
        };
        var first = await Result(await Hook("northpaw", key, payload));
        var again = await Result(await Hook("northpaw", key, payload));
        Assert.Equal("Created", first.GetProperty("outcome").GetString());
        Assert.Equal("Duplicate", again.GetProperty("outcome").GetString());
        Assert.Equal(first.GetProperty("leadId").GetString(), again.GetProperty("leadId").GetString());
    }

    [Fact]
    public async Task Spam_and_unreachable_leads_are_rejected_and_logged()
    {
        var (_, key) = await NewSource("falcon", "WebForm");
        var spam = await Result(await Hook("falcon", key, new { email = Email(), _gotcha = "http://spam.example" }));
        Assert.Equal("Rejected", spam.GetProperty("outcome").GetString());
        var nothing = await Result(await Hook("falcon", key, new { firstName = "No", phone = "12" }));
        Assert.Equal("Rejected", nothing.GetProperty("outcome").GetString());
        Assert.Contains("phone", nothing.GetProperty("reason").GetString());

        var log = (await Json(AsAdmin, "/api/crm/w/falcon/intake/events?take=5")).EnumerateArray().ToList();
        Assert.Contains(log, e => e.GetProperty("id").GetInt64() == nothing.GetProperty("eventId").GetInt64()
            && e.GetProperty("outcome").GetString() == "Rejected");
    }

    [Fact]
    public async Task Only_managers_manage_sources_and_import()
    {
        var seat = await factory.As(Cara, "Agent").PostAsJsonAsync("/api/crm/w/northpaw/intake/sources", new { kind = "WebForm", name = "Nope" });
        Assert.Equal(HttpStatusCode.Forbidden, seat.StatusCode);
        var viewer = await factory.As(Vera, "Viewer").GetAsync("/api/crm/w/northpaw/intake/events");
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        var import = await factory.As(Ben, "Agent").PostAsync("/api/crm/w/falcon/import/contacts",
            new StringContent("Email\nx@example.com\n", Encoding.UTF8, "text/csv"));
        Assert.Equal(HttpStatusCode.Forbidden, import.StatusCode);
    }

    [Fact]
    public async Task Source_key_is_shown_once_and_can_be_rotated()
    {
        var (source, key) = await NewSource("northpaw", "Api");
        var list = (await Json(AsAdmin, "/api/crm/w/northpaw/intake/sources")).GetRawText();
        Assert.DoesNotContain(key, list);
        Assert.Contains(key[..10], list);                       // the prefix is listed so keys can be told apart

        var rotated = await AsAdmin.PostAsync($"/api/crm/w/northpaw/intake/sources/{source}/rotate-key", null);
        var newKey = (await rotated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await Hook("northpaw", key, new { email = Email() })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Hook("northpaw", newKey, new { email = Email() })).StatusCode);
    }

    [Fact]
    public async Task Csv_dry_run_saves_nothing_and_the_import_uses_stage_and_assignee()
    {
        var email = Email();
        var csv = "First Name,Last Name,Email 1,Phone 1,Stage,Assigned To,Tags\n" +
                  $"Ivy,Stone,{email},,Samples sent,Cara Seat,stockist\n" +
                  $"Ivy,Stone,{email.ToUpperInvariant()},,,,repeat\n" +
                  "No,Contact,,,,,\n";
        var before = (await Json(AsAdmin, "/api/crm/w/northpaw/contacts?pageSize=1")).GetProperty("total").GetInt32();

        var dry = await Json(await Upload("/api/crm/w/northpaw/import/contacts?dryRun=true", csv));
        var outcomes = dry.GetProperty("preview").EnumerateArray().Select(r => r.GetProperty("outcome").GetString()).ToArray();
        Assert.Equal(new[] { "New", "Merge", "Skip" }, outcomes);
        Assert.Equal(before, (await Json(AsAdmin, "/api/crm/w/northpaw/contacts?pageSize=1")).GetProperty("total").GetInt32());

        var done = await Json(await Upload("/api/crm/w/northpaw/import/contacts?dryRun=false", csv));
        var results = done.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(new[] { "Created", "Merged", "Rejected" }, results.Select(r => r.GetProperty("outcome").GetString()).ToArray());
        Assert.Equal("Cara Seat", results[0].GetProperty("assignedTo").GetString());

        var lead = await Json(AsAdmin, $"/api/crm/w/northpaw/leads/{results[0].GetProperty("leadId").GetString()}");
        Assert.Equal("Samples sent", lead.GetProperty("lead").GetProperty("stageName").GetString());
        Assert.Equal(before + 1, (await Json(AsAdmin, "/api/crm/w/northpaw/contacts?pageSize=1")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Adding_a_contact_with_a_known_phone_in_another_format_is_a_conflict()
    {
        var local = Phone();
        var created = await AsAdmin.PostAsJsonAsync("/api/crm/w/harbourline/contacts", new { firstName = "Phone", phone = local });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var again = await AsAdmin.PostAsJsonAsync("/api/crm/w/harbourline/contacts",
            new { firstName = "Phone", phone = "+44 " + local[1..] });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(id, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("contactId").GetString());
    }

    [Fact]
    public async Task Stored_phones_are_e164_after_the_day4_upgrade()
    {
        var contacts = (await Json(AsAdmin, "/api/crm/w/falcon/contacts?pageSize=100")).GetProperty("items").EnumerateArray();
        Assert.All(contacts.Select(c => c.GetProperty("phone").GetString()).Where(p => p is not null),
            p => Assert.Matches(@"^\+[1-9]\d{7,14}$", p!));
    }

    [Fact]
    public async Task Sample_button_runs_the_same_path_and_shows_up_in_the_log()
    {
        var (source, _) = await NewSource("falcon", "Quiz");
        var res = await AsAdmin.PostAsync($"/api/crm/w/falcon/intake/sources/{source}/sample", null);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var result = await Result(res);
        Assert.Contains(result.GetProperty("outcome").GetString(), new[] { "Created", "Merged" });   // Merged on a re-run
        var lead = await Json(AsAdmin, $"/api/crm/w/falcon/leads/{result.GetProperty("leadId").GetString()}");
        Assert.Contains("Bedrooms: 3", lead.GetProperty("notes").GetString());
    }

    // ---- helpers ----

    private async Task<(string Id, string Key)> NewSource(string ws, string kind)
    {
        var res = await AsAdmin.PostAsJsonAsync($"/api/crm/w/{ws}/intake/sources", new { kind, name = $"Test {kind} {Guid.NewGuid():N}"[..30] });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("source").GetProperty("id").GetString()!, body.GetProperty("key").GetString()!);
    }

    private Task<HttpResponseMessage> Hook(string ws, string key, object body)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-GrowthDesk-Key", key);
        return client.PostAsJsonAsync($"/api/hooks/{ws}", body);
    }

    private Task<HttpResponseMessage> Upload(string path, string csv)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "contacts.csv");
        return AsAdmin.PostAsync(path, form);
    }

    /// The first result of a hook or sample answer.
    private static async Task<JsonElement> Result(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("results")[0];
    }

    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Email() => $"intake-{Guid.NewGuid():N}@example.com";

    /// A UK mobile in national format that no seed contact uses (the seed has 07700 900xxx).
    private static string Phone() => $"07700 9{Random.Shared.Next(10000, 90000)}";
}
