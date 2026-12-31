using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Journeys;
using GrowthDesk.Crm.Api.Payments;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Crm.Api.WarRoom;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 36 against the real database: replays that happen once, pauses that keep, hold or leave out, and incidents that open
/// once for each cause. The watcher and the queues are off in tests; each test runs a pass itself.
[Collection(CrmCollection.Name)]
public sealed class WarRoomTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Ben = "agent@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Paw = "/api/crm/w/northpaw", Harbour = "/api/crm/w/harbourline";
    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private HttpClient AsBen => factory.As(Ben, "Agent");
    private HttpClient AsVera => factory.As(Vera, "Viewer");

    // ---- replay ----

    [Fact]
    public async Task The_sample_failure_opens_an_incident_and_its_replay_counts_the_refund_once()
    {
        var id = Guid.Parse((await Json(await AsAdmin.PostAsync($"{Paw}/war-room/sample", null))).GetProperty("id").GetString()!);
        var view = await Json(AsAdmin, $"{Paw}/war-room");
        var row = view.GetProperty("failed").EnumerateArray().Single(f => f.GetProperty("id").GetString() == id.ToString());
        Assert.Equal(("store", "Dead"), (Str(row, "kind"), Str(row, "status")));
        Assert.Contains("hasn't arrived yet", Str(row, "reason"));
        var incident = await IncidentOf(id.ToString());
        Assert.Equal(IncidentStatus.Open, incident.Status);

        // two people press at the same moment: one of them wins
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AsAdmin.PostAsJsonAsync($"{Paw}/war-room/replay", new { kind = "store", id })));
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(3, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        await RunQueue();
        var ev = await Db(db => db.CommerceEvents.SingleAsync(e => e.Id == id), "northpaw");
        Assert.Equal((CommerceEventStatus.Done, 1), (ev.Status, ev.Attempts));
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/replay", new { kind = "store", id })).StatusCode);

        // forced through the handler once more, the refund still counts once
        await Db(async db => await db.CommerceEvents.Where(e => e.Id == id).ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, CommerceEventStatus.Pending)), "northpaw");
        await RunQueue();
        using var payload = JsonDocument.Parse(ev.Payload);
        var orderId = payload.RootElement.GetProperty("order_id").GetInt64();
        var order = await Db(db => db.Orders.SingleAsync(o => o.ExternalId == orderId), "northpaw");
        Assert.Equal((5.00m, 1), (order.Refunded, order.RefundIds.Count));

        // the incident shows it as solved, holds the replay as a note, and stays open until a manager writes the cause
        var detail = await Json(AsVera, $"{Paw}/war-room/incidents/{incident.Id}");
        Assert.Contains(detail.GetProperty("failures").EnumerateArray(), f => Str(f, "state") == "Solved");
        Assert.Contains(detail.GetProperty("notes").EnumerateArray(), n => Str(n, "text").StartsWith("Replay: 1 delivery is back"));
        Assert.Equal("Open", Str(detail.GetProperty("incident"), "status"));
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/incidents/{incident.Id}/close", new { cause = " " })).StatusCode);
        var closed = await Json(await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/incidents/{incident.Id}/close", new { cause = "The refund overtook its order." }));
        Assert.Equal(("Closed", "The refund overtook its order."), (Str(closed.GetProperty("incident"), "status"), Str(closed.GetProperty("incident"), "cause")));
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/incidents/{incident.Id}/close", new { cause = "Again." })).StatusCode);

        // what was in a closed incident doesn't open a new one; the next failure does
        await Watch("northpaw");
        Assert.Equal(incident.Id, (await IncidentOf(id.ToString())).Id);
        var second = Str(await Json(await AsAdmin.PostAsync($"{Paw}/war-room/sample", null)), "id");
        Assert.NotEqual(incident.Id, (await IncidentOf(second)).Id);
    }

    [Fact]
    public async Task A_failed_access_change_is_handed_over_once_with_the_grants_own_id()
    {
        try
        {
            factory.Access.Fail = true;
            var paid = await Json(await AsAdmin.PostAsJsonAsync($"{Paw}/payments/samples", new { kind = "paid" }));
            var grantId = paid.GetProperty("payment").GetProperty("grantId").GetGuid();
            Assert.Equal(paid.GetProperty("payment").GetProperty("id").GetGuid(), grantId);   // so a payment applied again names the same grant
            Assert.Contains((await Json(AsAdmin, $"{Paw}/war-room")).GetProperty("failed").EnumerateArray(),
                f => Str(f, "kind") == "access" && Str(f, "id") == grantId.ToString());
            await Watch("northpaw");
            Assert.Equal("access", (await IncidentOf(grantId.ToString())).Key);

            var still = await Json(await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/replay", new { kind = "access", id = grantId }));
            Assert.Equal((0, 1), (still.GetProperty("done").GetInt32(), still.GetProperty("failed").GetInt32()));

            factory.Access.Fail = false;
            var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AsAdmin.PostAsJsonAsync($"{Paw}/war-room/replay", new { kind = "access", id = grantId })));
            Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
            Assert.Single(factory.Access.For(grantId));
        }
        finally { factory.Access.Fail = false; }
    }

    [Fact]
    public async Task A_failed_journey_alert_is_sent_again_with_the_same_delivery_id()
    {
        var notifier = new FakeNotifier { Outcome = "Failed" };
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IJourneyNotifier>(notifier)));
        var tag = Tag();
        var journey = await NewJourney(tag, notifyOnly: true);
        try
        {
            await NewLead(tag);
            await host.Services.GetRequiredService<JourneyEngine>().RunOnceAsync(DateTime.UtcNow, default);
            var ev = await Db(db => db.JourneyEvents.SingleAsync(e => e.JourneyId == journey && e.Outcome == "Failed"));
            var ava = As(host, Admin, "Admin");
            var replay = new { kind = "alerts", id = ev.Id.ToString() };
            Assert.Equal(1, (await Json(await ava.PostAsJsonAsync($"{Harbour}/war-room/replay", replay))).GetProperty("failed").GetInt32());

            (notifier.Outcome, notifier.Wait) = ("Notified", TimeSpan.FromMilliseconds(300));
            var before = notifier.Notices.Count;
            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ava.PostAsJsonAsync($"{Harbour}/war-room/replay", replay)));
            Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
            Assert.Equal(before + 1, notifier.Notices.Count);
            var mine = notifier.Notices.Where(n => n.Journey.EndsWith(tag)).ToList();   // Harbourline's own journeys tell the team too
            Assert.Equal(3, mine.Count);
            Assert.Single(mine.Select(n => (n.Delivery, n.Note)).Distinct());
            Assert.EndsWith("-1", mine[0].Delivery);
            Assert.Equal("Notified", (await Db(db => db.JourneyEvents.SingleAsync(e => e.Id == ev.Id))).Outcome);
        }
        finally { await Off(journey); }
    }

    // ---- pause and resume ----

    [Fact]
    public async Task Deliveries_wait_while_the_store_is_paused_and_are_applied_after_it()
    {
        await Json(await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/pause", new { key = "store", reason = "Test: prices look wrong" }));
        try
        {
            Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/pause", new { key = "store", reason = "Again" })).StatusCode);
            var sent = await Json(await AsAdmin.PostAsJsonAsync($"{Paw}/commerce/samples", new { kind = "order" }));
            var id = sent[0].GetProperty("result").GetProperty("eventId").GetGuid();
            Assert.Equal("Queued", Str(sent[0].GetProperty("result"), "outcome"));   // Shopify gets its answer as always
            await RunQueue();
            Assert.Equal((CommerceEventStatus.Pending, 0), await State(id));
            var row = await Automation(Paw, "store");
            Assert.Equal(("Paused", "Test: prices look wrong"), (Str(row, "state"), Str(row, "reason")));
            Assert.True(row.GetProperty("waiting").GetInt32() >= 1);
            Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsync($"{Paw}/war-room/sample", null)).StatusCode);
            // payments have a queue of their own
            Assert.Equal("Paid", Str((await Json(await AsAdmin.PostAsJsonAsync($"{Paw}/payments/samples", new { kind = "paid" }))).GetProperty("payment"), "status"));

            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => AsAdmin.PostAsJsonAsync($"{Paw}/war-room/resume", new { key = "store" })));
            Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
            await RunQueue();
            Assert.Equal((CommerceEventStatus.Done, 1), await State(id));
            Assert.Equal("Running", Str(await Automation(Paw, "store"), "state"));
        }
        finally { await AsAdmin.PostAsJsonAsync($"{Paw}/war-room/resume", new { key = "store" }); }
    }

    [Fact]
    public async Task A_paused_journey_keeps_everybody_in_place_and_sends_nothing()
    {
        var tag = Tag();
        var journey = await NewJourney(tag);
        var key = $"journey:{journey}";
        try
        {
            var before = await NewLead(tag);
            var engine = factory.Services.GetRequiredService<JourneyEngine>();
            await engine.RunOnceAsync(DateTime.UtcNow, default);
            var first = await Db(db => db.JourneyEnrollments.SingleAsync(e => e.JourneyId == journey && e.ContactId == before));
            Assert.Equal((EnrollmentStatus.Active, 1), (first.Status, first.NextStep));   // the second step waits two days

            await Json(await AsBen.PostAsJsonAsync($"{Harbour}/war-room/pause", new { key, reason = "The text has a wrong price" }));   // a seat may pull the cord
            Assert.Equal(HttpStatusCode.Forbidden, (await AsBen.PostAsJsonAsync($"{Harbour}/war-room/resume", new { key })).StatusCode);
            var (during, late) = (await NewLead(tag), await NewLead(tag));
            await engine.RunOnceAsync(DateTime.UtcNow, default);
            await engine.RunOnceAsync(DateTime.UtcNow.AddDays(2.5), default);   // also what was due long ago
            var held = await Db(db => db.JourneyEnrollments.Where(e => e.JourneyId == journey).ToListAsync());
            Assert.Equal(3, held.Count);
            Assert.All(held, e => Assert.Equal(EnrollmentStatus.Active, e.Status));
            Assert.Equal([0, 0, 1], held.Select(e => e.NextStep).Order());
            Assert.Equal(1, await Db(db => db.JourneyEvents.CountAsync(e => e.JourneyId == journey)));   // only the message from before

            // a message that the journey had written before the pause waits too
            var (fresh, old) = (await NewOutbound(first, DateTime.UtcNow.AddMinutes(-5)), await NewOutbound(first, DateTime.UtcNow.AddHours(-30)));
            await factory.Services.GetRequiredService<OutboxProcessor>().ProcessDueAsync(DateTime.UtcNow, default);
            Assert.Equal(OutboundStatus.Queued, (await Db(db => db.Outbound.SingleAsync(m => m.Id == fresh))).Status);

            // as if the pause had begun three days ago, and one lead had come two days ago
            var three = DateTime.UtcNow.AddDays(-3);
            await Db(async db =>
            {
                await db.Journeys.Where(j => j.Id == journey).ExecuteUpdateAsync(u => u.SetProperty(j => j.PausedAt, three));
                await db.JourneyEnrollments.Where(e => e.Id == first.Id).ExecuteUpdateAsync(u => u.SetProperty(e => e.StartedAt, three.AddHours(-1)).SetProperty(e => e.NextAt, three.AddHours(5)));
                return await db.JourneyEnrollments.Where(e => e.JourneyId == journey && e.ContactId == late)
                    .ExecuteUpdateAsync(u => u.SetProperty(e => e.StartedAt, three.AddDays(1)).SetProperty(e => e.NextAt, three.AddDays(1)));
            });
            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/resume", new { key })));
            var outcome = Str(await Json(answers.Single(a => a.StatusCode == HttpStatusCode.OK)), "outcome");
            Assert.Equal("2 people go on where they stopped. 1 left out: their first message would have been too late. 1 waiting message was over a day late and not sent.", outcome);

            var after = (await Db(db => db.JourneyEnrollments.Where(e => e.JourneyId == journey).ToListAsync())).ToDictionary(e => e.ContactId);
            Assert.Equal(EnrollmentStatus.Stopped, after[late].Status);
            Assert.InRange(after[before].NextAt, DateTime.UtcNow.AddHours(4.9), DateTime.UtcNow.AddHours(5.1));   // five hours, as when it was paused
            Assert.Equal(OutboundStatus.Blocked, (await Db(db => db.Outbound.SingleAsync(m => m.Id == old))).Status);
            await engine.RunOnceAsync(DateTime.UtcNow, default);
            Assert.Equal(1, (await Db(db => db.JourneyEnrollments.SingleAsync(e => e.JourneyId == journey && e.ContactId == during))).NextStep);
            await factory.Services.GetRequiredService<OutboxProcessor>().ProcessDueAsync(DateTime.UtcNow, default);
            Assert.NotEqual(OutboundStatus.Queued, (await Db(db => db.Outbound.SingleAsync(m => m.Id == fresh))).Status);
        }
        finally
        {
            await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/resume", new { key });
            await Off(journey);
        }
    }

    [Fact]
    public async Task Switched_off_automations_have_nothing_to_pause_and_viewers_change_nothing()
    {
        var off = (await Json(AsAdmin, $"{Harbour}/war-room")).GetProperty("automations").EnumerateArray().First(a => Str(a, "state") == "Off");
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/pause", new { key = Str(off, "key"), reason = "Just in case" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/pause", new { key = "everything", reason = "Just in case" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/pause", new { key = "store", reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/replay", new { kind = "everything" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await AsVera.GetAsync($"{Paw}/war-room")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AsVera.GetAsync($"{Paw}/war-room/badge")).StatusCode);
        foreach (var (path, body) in new (string, object)[]
                 {
                     ("pause", new { key = "store", reason = "No" }), ("resume", new { key = "store" }), ("replay", new { kind = "store" }), ("sample", new { }),
                     ("incidents", new { title = "Nope", text = "Nope" }), ($"incidents/{Guid.NewGuid()}/notes", new { text = "Nope" }), ($"incidents/{Guid.NewGuid()}/close", new { cause = "Nope" }),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Paw}/war-room/{path}", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AsBen.PostAsJsonAsync($"{Harbour}/war-room/replay", new { kind = "store" })).StatusCode);
        // Claude reads and changes nothing here
        var claude = factory.AsClaude(Admin, "Admin", "northpaw", "write");
        Assert.Equal(HttpStatusCode.OK, (await claude.GetAsync($"{Paw}/war-room")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await claude.PostAsJsonAsync($"{Paw}/war-room/pause", new { key = "store", reason = "Claude" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await factory.As("nobody@growthdesk.test", "Agent").GetAsync($"{Paw}/war-room")).StatusCode);
    }

    // ---- incidents ----

    [Fact]
    public async Task The_team_is_told_once_for_each_incident_and_a_long_pause_is_one()
    {
        var alerts = new RecordingAlerts();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ITeamAlerts>(alerts)));
        var tag = Tag();
        var journey = await NewJourney(tag);
        var key = $"journey:{journey}";
        try
        {
            await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/pause", new { key, reason = "Forgotten on purpose" }));
            await Watch("harbourline");
            Assert.False(await Db(db => db.Incidents.AnyAsync(i => i.Key == $"pause:{key}")));   // an hour's pause is nobody's business
            await Db(async db => await db.Pauses.Where(p => p.Key == key).ExecuteUpdateAsync(u => u.SetProperty(p => p.PausedAt, DateTime.UtcNow.AddHours(-25))));

            alerts.Fail = true;
            var passes = host.Services.GetRequiredService<WarRoomPasses>();
            await passes.RunAsync(default);
            var incident = await Db(db => db.Incidents.SingleAsync(i => i.Key == $"pause:{key}"));
            Assert.Equal((null, 1), (incident.AlertedAt, incident.AlertTries));
            alerts.Fail = false;
            await passes.RunAsync(default);   // claimed a moment ago: not again at once
            Assert.Empty(alerts.About(incident));
            await Db(async db => await db.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AlertClaimedAt, DateTime.UtcNow.AddMinutes(-6))));
            await passes.RunAsync(default);
            await passes.RunAsync(default);
            Assert.Single(alerts.About(incident));
            incident = await Db(db => db.Incidents.SingleAsync(i => i.Id == incident.Id));
            Assert.NotNull(incident.AlertedAt);
            Assert.Equal(1, incident.Failures);

            // the resume is written into it, and it shows as solved
            await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/resume", new { key }));
            var detail = await Json(AsAdmin, $"{Harbour}/war-room/incidents/{incident.Id}");
            Assert.StartsWith("Resumed.", Str(detail.GetProperty("notes")[0], "text"));
            Assert.Equal("Solved", Str(detail.GetProperty("failures")[0], "state"));
            await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/incidents/{incident.Id}/close", new { cause = "Nobody resumed it after the fix." }));
        }
        finally
        {
            await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/resume", new { key });
            await Off(journey);
        }
    }

    [Fact]
    public async Task A_person_writes_down_an_incident_and_the_team_adds_to_it()
    {
        var made = await Json(await AsBen.PostAsJsonAsync($"{Harbour}/war-room/incidents", new { title = "The phone line was dead", text = "From 9 to 10, says a customer." }));
        var id = Str(made.GetProperty("incident"), "id");
        Assert.Equal(HttpStatusCode.BadRequest, (await AsBen.PostAsJsonAsync($"{Harbour}/war-room/incidents/{id}/notes", new { text = "" })).StatusCode);
        Assert.Equal(2, (await Json(await AsBen.PostAsJsonAsync($"{Harbour}/war-room/incidents/{id}/notes", new { text = "The provider had an outage." }))).GetProperty("notes").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await AsBen.PostAsJsonAsync($"{Harbour}/war-room/incidents/{id}/close", new { cause = "Outage" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AsAdmin.GetAsync($"{Paw}/war-room/incidents/{id}")).StatusCode);   // another workspace's
        await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/war-room/incidents/{id}/close", new { cause = "An outage at the provider" }));
    }

    // ---- helpers ----

    private sealed class FakeNotifier : IJourneyNotifier
    {
        public string Outcome { get; set; } = "Notified";
        public TimeSpan Wait { get; set; }
        public List<JourneyNotice> Notices { get; } = [];

        public async Task<(string Outcome, string Detail)> NotifyAsync(JourneyNotice notice, CancellationToken ct)
        {
            await Task.Delay(Wait, ct);
            lock (Notices) Notices.Add(notice);
            return (Outcome, Outcome == "Failed" ? "n8n answered 500." : "n8n told the team");
        }
    }

    private sealed class RecordingAlerts : ITeamAlerts
    {
        private readonly List<string> _sent = [];
        public bool Fail { get; set; }
        public List<string> About(Incident i) => _sent.Where(t => t.Contains(i.Id.ToString())).ToList();
        public Task<TeamAlertResult> SendAsync(string text, CancellationToken ct) => SendAsync(text, null, null, ct);

        public Task<TeamAlertResult> SendAsync(string text, string? emailSubject, string? emailBody, CancellationToken ct)
        {
            if (Fail) return Task.FromResult(new TeamAlertResult("Failed: down", "Off", "Failed"));
            _sent.Add(text);
            return Task.FromResult(new TeamAlertResult("Sent", "Off", "Sent"));
        }
    }

    private static HttpClient As(WebApplicationFactory<Program> host, string email, string role)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CrmFactory.TokenFor(email, role));
        return client;
    }

    private async Task<T> Db<T>(Func<CrmDb, Task<T>> work, string slug = "harbourline")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Slug == slug);
        scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
        return await work(db);
    }

    private async Task Watch(string slug)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var ws = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().SingleAsync(w => w.Slug == slug);
        scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
        await scope.ServiceProvider.GetRequiredService<IncidentWatcher>().WatchAsync(ws, default);
    }

    private Task<Incident> IncidentOf(string refId) =>
        Db(db => db.Incidents.SingleAsync(i => db.IncidentFailures.Any(f => f.IncidentId == i.Id && f.RefId == refId)), "northpaw");

    private Task RunQueue() => factory.Services.GetRequiredService<CommerceProcessor>().RunOnceAsync(DateTime.UtcNow, default);

    private Task<(CommerceEventStatus, int)> State(Guid id) =>
        Db(async db => await db.CommerceEvents.Where(e => e.Id == id).Select(e => new ValueTuple<CommerceEventStatus, int>(e.Status, e.Attempts)).SingleAsync(), "northpaw");

    private async Task<JsonElement> Automation(string path, string key) =>
        (await Json(AsAdmin, $"{path}/war-room")).GetProperty("automations").EnumerateArray().Single(a => Str(a, "key") == key);

    private static string Tag() => $"day36-{Guid.NewGuid():N}"[..20];

    /// For leads with the tag: a message at once and another after two days; or only "tell the team".
    private async Task<Guid> NewJourney(string tag, bool notifyOnly = false)
    {
        object Step(int delay, string action) => new { delayMinutes = delay, action, channel = "Email", subject = "Hello", body = "Hi {first_name}" };
        return (await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/journeys", new
        {
            name = $"Day36 {tag}", trigger = "LeadCreated", tagFilter = tag, stopOnReply = true, stopOnStageChange = true, skipImported = true, active = true,
            steps = notifyOnly ? new[] { Step(0, "NotifyTeam") } : [Step(0, "Message"), Step(2880, "Message")],
        }))).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Off(Guid journey) => AsAdmin.PostAsJsonAsync($"{Harbour}/journeys/{journey}/active", new { active = false });

    private async Task<Guid> NewLead(string tag)
    {
        var contactId = (await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/contacts",
            new { firstName = "War", lastName = "Day36", email = $"day36-{Guid.NewGuid():N}@example.com", tags = new[] { tag } }))).GetProperty("id").GetGuid();
        var sales = (await Json(AsAdmin, $"{Harbour}/pipelines")).EnumerateArray().Single(p => Str(p, "name") == "Sales");
        await Json(await AsAdmin.PostAsJsonAsync($"{Harbour}/leads", new { contactId, pipelineId = Str(sales, "id"), title = "Day36 lead" }));
        return contactId;
    }

    private Task<Guid> NewOutbound(JourneyEnrollment e, DateTime notBefore) => Db(async db =>
    {
        var m = new OutboundMessage
        {
            ContactId = e.ContactId, Channel = ConsentChannel.Email, Body = "Written before the pause", Status = OutboundStatus.Queued, NotBefore = notBefore,
            CreatedAt = notBefore, CreatedBy = "Journey: test", JourneyEnrollmentId = e.Id,
        };
        db.Outbound.Add(m);
        await db.SaveChangesAsync();
        return m.Id;
    });

    private static string Str(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
    private static async Task<JsonElement> Json(HttpClient client, string path) => await Json(await client.GetAsync(path));

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
}
