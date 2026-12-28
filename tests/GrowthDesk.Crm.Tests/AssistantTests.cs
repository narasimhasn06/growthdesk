using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 31 against the real database. The passes run on a clock the tests set, in years no other test uses, so nothing that
/// the seed or another test made is due. Falcon (Asia/Dubai, UTC+4) is the workspace, because the seed leaves its assistant off.
[Collection(CrmCollection.Name)]
public sealed class AssistantTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test", Ben = "agent@growthdesk.test";
    private const string Ws = "/api/crm/w/harbourline";

    /// A Tuesday in 2040 or later at this time in Dubai; every call another week.
    private static int _week = Random.Shared.Next(0, 5000);
    private static DateTime Tuesday(int hour, int minute = 0) =>
        new DateTime(2040, 1, 3, hour, minute, 0, DateTimeKind.Utc).AddDays(7 * Interlocked.Increment(ref _week)).AddHours(-4);

    [Fact]
    public async Task The_briefing_goes_out_once_a_day_and_not_before_its_hour()
    {
        await using var t = await Start(Tuesday(6, 59));
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);
        t.Clock.Now = t.Clock.Now.AddMinutes(1);
        await Task.WhenAll(t.Pass(), t.Pass(), t.Pass());   // three copies of the service at the same moment
        var (text, subject, body) = Assert.Single(t.Alerts.Sent);
        Assert.StartsWith("📋 Falcon Sports Academy, Tuesday ", text);
        Assert.StartsWith("Falcon Sports Academy: your briefing for Tuesday ", subject);
        Assert.StartsWith("Good morning. This is Tuesday ", body);
        await t.Pass();
        Assert.Single(t.Alerts.Sent);
        t.Clock.Now = t.Clock.Now.AddDays(1);
        await t.Pass();
        Assert.Equal(2, t.Alerts.Sent.Count);
    }

    [Fact]
    public async Task A_service_that_slept_through_the_morning_sends_nothing()
    {
        await using var t = await Start(Tuesday(11));
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);
    }

    [Fact]
    public async Task A_failed_briefing_is_tried_three_times_five_minutes_apart()
    {
        await using var t = await Start(Tuesday(7));
        t.Alerts.Answer = new("Failed: x", "Off", "Failed: y");
        foreach (var expected in new[] { 1, 1, 2, 2, 3, 3, 3 })   // every three minutes
        {
            await t.Pass();
            Assert.Equal(expected, t.Alerts.Sent.Count);
            t.Clock.Now = t.Clock.Now.AddMinutes(3);
        }
        var row = await t.Db(db => db.Briefings.OrderByDescending(b => b.Day).FirstAsync());
        Assert.Equal((BriefingStatus.Failed, 3, (DateTime?)null), (row.Status, row.Attempts, row.SentAt));
    }

    [Fact]
    public async Task A_try_that_was_cut_off_is_repeated()
    {
        await using var t = await Start(Tuesday(7));
        await t.Db(async db =>
        {
            db.Briefings.Add(new Briefing { Day = DateOnly.FromDateTime(t.Clock.Now.AddHours(4)), Status = BriefingStatus.Sending, Attempts = 1, ClaimedAt = t.Clock.Now, By = "Schedule" });
            return await db.SaveChangesAsync();
        });
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);   // it may still be running
        t.Clock.Now = t.Clock.Now.AddMinutes(5);
        await t.Pass();
        Assert.Single(t.Alerts.Sent);
    }

    [Fact]
    public async Task An_event_and_a_booking_get_one_reminder_an_hour_before()
    {
        await using var t = await Start(Tuesday(14));
        var id = await t.Event("Meet the accountant", t.Clock.Now.AddMinutes(61));
        var booking = await t.Booking(t.Clock.Now.AddMinutes(61));
        await t.Booking(t.Clock.Now.AddMinutes(90), BookingStatus.Cancelled);
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);   // 61 minutes: not yet
        t.Clock.Now = t.Clock.Now.AddMinutes(1);
        await Task.WhenAll(t.Pass(), t.Pass(), t.Pass());
        await t.Pass();
        Assert.Equal(2, t.Alerts.Sent.Count);
        var (text, subject, body) = t.Alerts.Sent.Single(a => a.Text.Contains("accountant"));
        Assert.StartsWith("⏰ Falcon Sports Academy: Meet the accountant in 1 hour, at 3:01pm.\n", text);
        Assert.Equal("Falcon Sports Academy: Meet the accountant in 1 hour", subject);
        Assert.Contains("Where: The office", body);
        Assert.NotNull((await t.Db(db => db.TeamEvents.SingleAsync(e => e.Id == id))).RemindedAt);
        Assert.NotNull((await t.Db(db => db.Bookings.SingleAsync(b => b.Id == booking))).RemindedAt);
        t.Clock.Now = t.Clock.Now.AddMinutes(45);
        await t.Pass();
        Assert.Equal(2, t.Alerts.Sent.Count);   // the cancelled one stays silent
    }

    [Fact]
    public async Task A_failed_reminder_is_tried_again_but_not_for_ever_and_never_after_the_start()
    {
        await using var t = await Start(Tuesday(14));
        t.Alerts.Answer = new("Failed: x", "Off", "Off");
        await t.Event("Failing", t.Clock.Now.AddMinutes(60));
        for (var i = 0; i < 12; i++) { await t.Pass(); t.Clock.Now = t.Clock.Now.AddMinutes(1); }
        Assert.Equal(3, t.Alerts.Sent.Count);

        t.Alerts.Sent.Clear();
        await t.Event("Already started", t.Clock.Now.AddMinutes(-1));
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);
    }

    [Fact]
    public async Task Nothing_goes_out_while_both_are_switched_off()
    {
        await using var t = await Start(Tuesday(7), on: false);
        await t.Event("Silent", t.Clock.Now.AddMinutes(30));
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);
    }

    [Fact]
    public async Task An_event_moved_after_its_reminder_gets_another_one()
    {
        var ava = factory.As(Admin, "Admin");
        var soon = London(DateTime.UtcNow.AddDays(3));
        var row = await Json(await ava.PostAsJsonAsync($"{Ws}/events", Body("Move me", soon)));
        var id = row.GetProperty("id").GetGuid();
        Assert.Equal(("event", "waits", true), (row.GetProperty("kind").GetString(), row.GetProperty("reminder").GetString(), row.GetProperty("canChange").GetBoolean()));
        await InHarbourline(factory.Services, db => db.TeamEvents.Where(e => e.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.RemindedAt, DateTime.UtcNow).SetProperty(e => e.ReminderNote, "Telegram: Sent").SetProperty(e => e.ReminderTries, 1)));

        row = await Json(await ava.PutAsJsonAsync($"{Ws}/events/{id}", Body("Same time, new name", soon)));
        Assert.Equal("sent", row.GetProperty("reminder").GetString());
        row = await Json(await ava.PutAsJsonAsync($"{Ws}/events/{id}", Body("New time", soon.AddHours(1))));
        Assert.Equal("waits", row.GetProperty("reminder").GetString());
        Assert.Contains((await Json(await ava.GetAsync($"{Ws}/assistant"))).GetProperty("agenda").EnumerateArray(), a => a.GetProperty("title").GetString() == "New time");
        Assert.Equal(HttpStatusCode.NoContent, (await ava.DeleteAsync($"{Ws}/events/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ava.DeleteAsync($"{Ws}/events/{id}")).StatusCode);
    }

    [Fact]
    public async Task Who_may_do_what()
    {
        var ava = factory.As(Admin, "Admin");
        var vera = factory.As(Vera, "Viewer");
        var ben = factory.As(Ben, "Agent");
        var soon = Body("Rights", London(DateTime.UtcNow.AddDays(2)));

        var seen = await Json(await vera.GetAsync($"{Ws}/assistant"));
        Assert.Equal((7, 60), (seen.GetProperty("settings").GetProperty("briefingHour").GetInt32(), seen.GetProperty("settings").GetProperty("reminderMinutes").GetInt32()));
        Assert.Equal("Today", seen.GetProperty("now").GetProperty("sections")[0].GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsJsonAsync($"{Ws}/events", soon)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsync($"{Ws}/assistant/send", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PutAsJsonAsync($"{Ws}/assistant/settings", new { briefingHour = 8 })).StatusCode);

        var avas = (await Json(await ava.PostAsJsonAsync($"{Ws}/events", soon))).GetProperty("id").GetGuid();
        var bens = (await Json(await ben.PostAsJsonAsync($"{Ws}/events", soon))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.DeleteAsync($"{Ws}/events/{avas}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PostAsync($"{Ws}/assistant/send", null)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Json(await ben.GetAsync($"{Ws}/assistant"))).GetProperty("last").ValueKind);   // about everyone's customers
        Assert.Equal(HttpStatusCode.NotFound, (await ava.DeleteAsync($"/api/crm/w/northpaw/events/{avas}")).StatusCode);        // another workspace
        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync($"{Ws}/events/{bens}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ava.DeleteAsync($"{Ws}/events/{avas}")).StatusCode);

        var claude = factory.AsClaude(Admin, "Admin", "harbourline", "write");
        Assert.Equal(HttpStatusCode.OK, (await claude.GetAsync($"{Ws}/assistant")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await claude.PostAsJsonAsync($"{Ws}/events", soon)).StatusCode);
    }

    [Fact]
    public async Task Wrong_input_is_refused_by_field()
    {
        var ava = factory.As(Admin, "Admin");
        var res = await ava.PostAsJsonAsync($"{Ws}/events", new { title = " ", date = "2020-01-01", time = "10:00", minutes = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (var field in new[] { "title", "time", "minutes" }) Assert.True(errors.TryGetProperty(field, out _), field);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PutAsJsonAsync($"{Ws}/assistant/settings", new { briefingHour = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PutAsJsonAsync($"{Ws}/assistant/settings", new { reminderMinutes = 7 })).StatusCode);
    }

    [Fact]
    public async Task Send_now_sends_again_and_counts_as_todays()
    {
        var alerts = new RecordingAlerts();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ITeamAlerts>(alerts)));
        var ava = host.CreateClient();
        ava.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CrmFactory.TokenFor(Admin, "Admin"));
        await InHarbourline(host.Services, db => db.Briefings.ExecuteDeleteAsync());

        var first = await Json(await ava.PostAsync($"{Ws}/assistant/send", null));
        Assert.Equal(("Sent", "Ava Admin", "rules"), (first.GetProperty("status").GetString(), first.GetProperty("by").GetString(), first.GetProperty("writtenBy").GetString()));
        await Json(await ava.PostAsync($"{Ws}/assistant/send", null));
        Assert.Equal(2, alerts.Sent.Count);
        Assert.Equal(1, await InHarbourline(host.Services, db => db.Briefings.CountAsync()));
        Assert.Equal(first.GetProperty("day").GetString(), (await Json(await ava.GetAsync($"{Ws}/assistant"))).GetProperty("last").GetProperty("day").GetString());
    }

    // ---- helpers ----

    private static DateTime London(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/London"));
    private static object Body(string title, DateTime local) =>
        new { title, date = local.ToString("yyyy-MM-dd"), time = local.ToString("HH:mm"), minutes = 30, place = "Office", notes = "" };

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<T> InHarbourline<T>(IServiceProvider services, Func<CrmDb, Task<T>> work) => InAsync(services, "harbourline", work);

    private static async Task<T> InAsync<T>(IServiceProvider services, string slug, Func<CrmDb, Task<T>> work)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(await db.Workspaces.AsNoTracking().SingleAsync(w => w.Slug == slug), null, MemberRole.Manager);
        return await work(db);
    }

    /// Falcon alone with its assistant on, at this moment. Dispose puts the switches back.
    private async Task<Run> Start(DateTime now, bool on = true)
    {
        var clock = new SetClock { Now = now };
        var alerts = new RecordingAlerts();
        // the start-up steps and the sign-in run on the real clock; only the passes get the one of the test
        await InAsync(factory.Services, "falcon", async db =>
        {
            await db.Workspaces.Where(w => w.Slug != "falcon").ExecuteUpdateAsync(u => u.SetProperty(w => w.BriefingEnabled, false).SetProperty(w => w.RemindersEnabled, false));
            return await db.Workspaces.Where(w => w.Slug == "falcon").ExecuteUpdateAsync(u => u.SetProperty(w => w.BriefingEnabled, on).SetProperty(w => w.RemindersEnabled, on));
        });
        return new Run(factory.Services, factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<ITeamAlerts>(alerts);
        })), clock, alerts);
    }

    private sealed class Run(IServiceProvider main, WebApplicationFactory<Program> host, SetClock clock, RecordingAlerts alerts) : IAsyncDisposable
    {
        public SetClock Clock => clock;
        public RecordingAlerts Alerts => alerts;
        public Task Pass() => host.Services.GetRequiredService<AssistantPasses>().RunAsync(default);
        public Task<T> Db<T>(Func<CrmDb, Task<T>> work) => InAsync(main, "falcon", work);

        public Task<Guid> Event(string title, DateTime startsAt) => Db(async db =>
        {
            var e = new TeamEvent { Title = title, StartsAt = startsAt, Place = "The office", By = "Test", CreatedAt = clock.Now };
            db.TeamEvents.Add(e);
            await db.SaveChangesAsync();
            return e.Id;
        });

        public Task<Guid> Booking(DateTime startsAt, BookingStatus status = BookingStatus.Booked) => Db(async db =>
        {
            var b = new Booking
            {
                ContactId = await db.Contacts.OrderBy(c => c.CreatedAt).Select(c => c.Id).FirstAsync(), Title = "Trial class", StartsAt = startsAt,
                Minutes = 60, Status = status, By = "Test", CreatedAt = clock.Now,
            };
            db.Bookings.Add(b);
            await db.SaveChangesAsync();
            return b.Id;
        });

        public async ValueTask DisposeAsync()
        {
            await host.DisposeAsync();
            await Db(async db =>
            {
                await db.Briefings.Where(b => b.Day.Year >= 2040).ExecuteDeleteAsync();
                await db.TeamEvents.Where(e => e.StartsAt.Year >= 2040).ExecuteDeleteAsync();
                await db.Bookings.Where(b => b.StartsAt.Year >= 2040).ExecuteDeleteAsync();
                await db.Workspaces.Where(w => w.Slug != "harbourline").ExecuteUpdateAsync(u => u.SetProperty(w => w.BriefingEnabled, false).SetProperty(w => w.RemindersEnabled, false));
                return await db.Workspaces.Where(w => w.Slug == "harbourline").ExecuteUpdateAsync(u => u.SetProperty(w => w.BriefingEnabled, true).SetProperty(w => w.RemindersEnabled, true));
            });
        }
    }

    private sealed class SetClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class RecordingAlerts : ITeamAlerts
    {
        private readonly Lock gate = new();
        public List<(string Text, string? Subject, string? Body)> Sent { get; } = [];
        public TeamAlertResult Answer { get; set; } = new("Sent", "Off", "Sent");
        public Task<TeamAlertResult> SendAsync(string text, CancellationToken ct) => SendAsync(text, null, null, ct);
        public Task<TeamAlertResult> SendAsync(string text, string? emailSubject, string? emailBody, CancellationToken ct)
        {
            lock (gate) Sent.Add((text, emailSubject, emailBody));
            return Task.FromResult(Answer);
        }
    }
}
