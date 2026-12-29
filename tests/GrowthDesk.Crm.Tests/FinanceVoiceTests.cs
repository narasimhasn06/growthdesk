using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Assistant;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Finance;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Crm.Api.Voice;
using GrowthDesk.Shared.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 32 against the real database, with stand-ins for Zoho Books, Telegram, the AI and Asana. The passes run on Falcon, on a
/// clock the tests set.
[Collection(CrmCollection.Name)]
public sealed class FinanceVoiceTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test", Ben = "agent@growthdesk.test";
    private const string Heard = """{"transcript":"Call the surveyor on Friday.","title":"Call the surveyor","details":null,"due":"2040-01-06"}""";
    private static readonly DateTime Monday8 = new(2040, 1, 9, 4, 0, 0, DateTimeKind.Utc);   // 8am in Dubai

    // ---- the finance report ----

    [Fact]
    public async Task The_report_goes_out_once_a_week_from_its_hour()
    {
        await using var t = await Start(Monday8.AddMinutes(-1));
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);
        t.Clock.Now = Monday8;
        await Task.WhenAll(t.Pass(), t.Pass(), t.Pass());
        var (text, subject, body) = Assert.Single(t.Alerts.Sent);
        Assert.StartsWith("💰 Falcon Sports Academy, week of 2 to 8 January 2040\n", text);
        Assert.Equal("Falcon Sports Academy: finance report for 2 to 8 January 2040", subject);
        Assert.Contains("OVERDUE", body);
        Assert.Equal((new DateOnly(2039, 12, 26), new DateOnly(2040, 1, 8)), t.Books.Asked[0]);   // the week and the one before
        t.Clock.Now = Monday8.AddHours(5);
        await t.Pass();
        Assert.Single(t.Alerts.Sent);
        t.Clock.Now = Monday8.AddDays(7);
        await t.Pass();
        Assert.Equal(2, t.Alerts.Sent.Count);
    }

    [Fact]
    public async Task Books_that_cannot_be_read_are_tried_three_times_and_then_the_team_is_told_once()
    {
        await using var t = await Start(Monday8);
        t.Books.Fail = "Zoho Books could not be reached.";
        for (var i = 0; i < 8; i++) { await t.Pass(); t.Clock.Now = t.Clock.Now.AddMinutes(3); }
        Assert.Equal(3, t.Books.Asked.Count);
        var (text, subject, _) = Assert.Single(t.Alerts.Sent);
        Assert.StartsWith("⚠️ Falcon Sports Academy: no finance report this week. Zoho Books could not be reached.", text);
        Assert.Null(subject);
        var row = await t.Db(db => db.FinanceReports.SingleAsync());
        Assert.Equal((BriefingStatus.Failed, 3, "Zoho Books could not be reached."), (row.Status, row.Attempts, row.Result));
    }

    [Fact]
    public async Task A_resend_that_fails_does_not_show_the_old_figures()
    {
        await using var t = await Start(Monday8);
        const string finance = "/api/crm/w/falcon/assistant/finance";
        var ava = t.As(Admin, "Admin");
        await Json(await ava.PostAsync(finance + "/send", null));
        t.Books.Fail = "Zoho Books could not be reached.";
        var again = await Json(await ava.PostAsync(finance + "/send", null));
        Assert.Equal(("Failed", "", "", JsonValueKind.Null), (again.GetProperty("status").GetString(), again.GetProperty("opening").GetString(),
            again.GetProperty("body").GetString(), again.GetProperty("sentAt").ValueKind));
        Assert.Single(t.Alerts.Sent);   // whoever pressed it reads the reason on the screen
    }

    [Fact]
    public async Task Nothing_goes_out_while_it_is_off_or_no_books_are_connected()
    {
        await using var t = await Start(Monday8, on: false);
        await t.Pass();
        await t.Db(db => db.Workspaces.Where(w => w.Slug == "falcon").ExecuteUpdateAsync(u => u.SetProperty(w => w.FinanceEnabled, true)));
        t.Books.Slug = "";
        await t.Pass();
        Assert.Empty(t.Alerts.Sent);
        Assert.Empty(t.Books.Asked);
    }

    [Fact]
    public async Task Only_managers_see_the_money_and_the_voice_notes()
    {
        await using var t = await Start(Monday8);
        const string finance = "/api/crm/w/falcon/assistant/finance", voice = "/api/crm/w/falcon/assistant/voice";
        var ava = t.As(Admin, "Admin");
        var sent = await Json(await ava.PostAsync(finance + "/send", null));
        Assert.Equal("Sent", sent.GetProperty("status").GetString());
        var seen = await Json(await ava.GetAsync(finance));
        Assert.True(seen.GetProperty("connected").GetBoolean());
        Assert.Contains("OVERDUE", seen.GetProperty("last").GetProperty("body").GetString());
        var saved = await Json(await ava.PutAsJsonAsync(finance, new { day = 0, hour = 9 }));
        Assert.Equal((0, 9), (saved.GetProperty("day").GetInt32(), saved.GetProperty("hour").GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PutAsJsonAsync(finance, new { day = 7 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PutAsJsonAsync(finance, new { hour = 3 })).StatusCode);
        Assert.True((await Json(await ava.GetAsync(voice))).GetProperty("connected").GetBoolean());

        const string h = "/api/crm/w/harbourline/assistant";
        foreach (var client in new[] { t.As(Vera, "Viewer"), t.As(Ben, "Agent"), t.With(CrmFactory.ClaudeToken(Admin, "Admin", "harbourline", "write")) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{h}/finance")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{h}/voice")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{h}/finance/send", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"{h}/finance", new { hour = 9 })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await ava.PostAsync($"{h}/finance/send", null)).StatusCode);   // these books are Falcon's
    }

    // ---- voice notes ----

    [Fact]
    public async Task A_voice_note_becomes_one_task_and_one_answer_however_often_telegram_sends_it()
    {
        await using var t = await Start(new DateTime(2040, 1, 3, 9, 0, 0, DateTimeKind.Utc));
        var id = $"777:{Guid.NewGuid():N}";
        Assert.Equal("Added", await t.Hand(id));
        Assert.Equal("Duplicate", await t.Hand(id));
        await Task.WhenAll(t.Work(), t.Work(), t.Work());
        await t.Work();
        var task = Assert.Single(t.Board.Made);
        Assert.Equal(("Call the surveyor", new DateOnly(2040, 1, 6)), (task.Title, task.DueOn!.Value));
        Assert.Contains("From a voice note by Ava: \"Call the surveyor on Friday.\"", task.Notes);
        Assert.StartsWith("✅ Task made in Asana: Call the surveyor\nDue: Friday 6 January\n", Assert.Single(t.Alerts.Sent).Text);
        Assert.Single(t.Files.Asked);
        var row = (await Json(await t.As(Admin, "Admin").GetAsync("/api/crm/w/falcon/assistant/voice"))).GetProperty("items")[0];
        Assert.Equal(("Done", "https://asana.test/1"), (row.GetProperty("status").GetString(), row.GetProperty("url").GetString()));
    }

    [Fact]
    public async Task A_try_cut_off_after_making_the_task_makes_no_second_one_and_does_not_listen_again()
    {
        await using var t = await Start(new DateTime(2040, 1, 3, 9, 0, 0, DateTimeKind.Utc));
        await t.Hand("777:cut");
        t.Board.FailAfterMaking = true;   // the task is made, the answer never comes
        await t.Work();
        Assert.Empty(t.Alerts.Sent);
        await t.Work();                   // too early
        t.Clock.Now = t.Clock.Now.AddMinutes(3);
        await t.Work();
        Assert.Single(t.Board.Made);
        Assert.Single(t.Files.Asked);
        Assert.StartsWith("✅", Assert.Single(t.Alerts.Sent).Text);
    }

    [Fact]
    public async Task Three_failures_or_a_wrong_setting_end_in_one_honest_answer()
    {
        await using var t = await Start(new DateTime(2040, 1, 3, 9, 0, 0, DateTimeKind.Utc));
        await t.Hand("777:down");
        t.Files.Fail = new("The recording could not be fetched from Telegram.");
        for (var i = 0; i < 6; i++) { await t.Work(); t.Clock.Now = t.Clock.Now.AddMinutes(3); }
        Assert.Equal(3, t.Files.Asked.Count);
        Assert.StartsWith("⚠️ Your voice note is not in Asana. The recording could not be fetched from Telegram.", Assert.Single(t.Alerts.Sent).Text);

        t.Files.Fail = null;
        t.Alerts.Sent.Clear();
        await t.Hand("777:token");
        t.Board.Fail = new("Asana refused the access token (ASANA_ACCESS_TOKEN).", again: false);
        await t.Work();
        Assert.Contains("ASANA_ACCESS_TOKEN", Assert.Single(t.Alerts.Sent).Text);   // no point in trying again
        Assert.Contains("I heard: \"Call the surveyor on Friday.\"", t.Alerts.Sent[0].Text);
    }

    [Fact]
    public async Task Nothing_to_do_or_too_long_makes_no_task()
    {
        await using var t = await Start(new DateTime(2040, 1, 3, 9, 0, 0, DateTimeKind.Utc), """{"transcript":"Good morning everyone.","title":null,"details":null,"due":null}""");
        await t.Hand("777:hello");
        await t.Hand("777:long", seconds: 600);
        await t.Work();
        Assert.Empty(t.Board.Made);
        Assert.Single(t.Files.Asked);   // the long one isn't even fetched
        Assert.Contains(t.Alerts.Sent, a => a.Text.StartsWith("🎙 No task made. I heard nothing that has to be done.\nI heard: \"Good morning everyone.\""));
        Assert.Contains(t.Alerts.Sent, a => a.Text.StartsWith("🎙 No task made. It is longer than 3 minutes."));
    }

    [Fact]
    public async Task Without_asana_the_note_is_handed_back_and_without_the_key_it_is_refused()
    {
        await using var t = await Start(new DateTime(2040, 1, 3, 9, 0, 0, DateTimeKind.Utc));
        t.Board.Slug = null;
        Assert.Equal("Off", await t.Hand("777:off"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await t.Host.CreateClient().PostAsJsonAsync("/internal/assistant/voice", new { externalId = "1:1", fileId = "x" })).StatusCode);
    }

    // ---- helpers ----

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<Run> Start(DateTime now, string heard = Heard, bool on = true)
    {
        var run = new Run { Main = factory.Services, Clock = { Now = now } };
        await run.Reset();
        await run.Db(async db =>
        {
            await db.Workspaces.ExecuteUpdateAsync(u => u.SetProperty(w => w.BriefingEnabled, false).SetProperty(w => w.RemindersEnabled, false).SetProperty(w => w.FinanceEnabled, false));
            return await db.Workspaces.Where(w => w.Slug == "falcon").ExecuteUpdateAsync(u => u.SetProperty(w => w.FinanceEnabled, on));
        });
        run.Host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(run.Clock);
            s.AddSingleton<ITeamAlerts>(run.Alerts);
            s.AddSingleton<IBooks>(run.Books);
            s.AddSingleton<ITaskBoard>(run.Board);
            s.AddSingleton<IVoiceFiles>(run.Files);
            s.AddSingleton<IChatClient>(new ScriptedChatClient(answer: _ => heard));
        }));
        return run;
    }

    private sealed class Run : IAsyncDisposable
    {
        public required IServiceProvider Main { get; init; }
        public WebApplicationFactory<Program> Host { get; set; } = null!;
        public SetClock Clock { get; } = new();
        public RecordingAlerts Alerts { get; } = new();
        public FakeBooks Books { get; } = new();
        public FakeBoard Board { get; } = new();
        public FakeFiles Files { get; } = new();

        public Task Pass() => Host.Services.GetRequiredService<AssistantPasses>().RunAsync(default);
        public Task Work() => Host.Services.GetRequiredService<VoicePasses>().RunAsync(default);
        /// The sign-in is checked on the clock of the machine, so the token is good whatever the test's clock says.
        public HttpClient As(string email, string role) => With(CrmFactory.TokenFor(email, role));
        public HttpClient With(string token)
        {
            var c = Host.CreateClient();
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return c;
        }

        public async Task<string?> Hand(string externalId, int seconds = 6)
        {
            var c = Host.CreateClient();
            c.DefaultRequestHeaders.Add(InternalKey.Header, CrmFactory.InternalKey);
            var res = await c.PostAsJsonAsync("/internal/assistant/voice", new { externalId, fileId = "file-1", mimeType = "audio/ogg", seconds, by = "Ava", at = Clock.Now });
            return (await Json(res)).GetProperty("outcome").GetString();
        }

        public async Task<T> Db<T>(Func<CrmDb, Task<T>> work)
        {
            await using var scope = Main.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(await db.Workspaces.AsNoTracking().SingleAsync(w => w.Slug == "falcon"), null, MemberRole.Manager);
            return await work(db);
        }

        public Task<int> Reset() => Db(async db =>
        {
            await db.FinanceReports.ExecuteDeleteAsync();
            return await db.VoiceTasks.ExecuteDeleteAsync();
        });

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Reset();
            await Db(db => db.Workspaces.ExecuteUpdateAsync(u => u.SetProperty(w => w.BriefingEnabled, w => w.Slug == "harbourline")
                .SetProperty(w => w.RemindersEnabled, w => w.Slug == "harbourline").SetProperty(w => w.FinanceEnabled, w => w.Slug == "harbourline")
                .SetProperty(w => w.FinanceDay, 1).SetProperty(w => w.FinanceHour, 8)));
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
        public Task<TeamAlertResult> SendAsync(string text, CancellationToken ct) => SendAsync(text, null, null, ct);
        public Task<TeamAlertResult> SendAsync(string text, string? emailSubject, string? emailBody, CancellationToken ct)
        {
            lock (gate) Sent.Add((text, emailSubject, emailBody));
            return Task.FromResult(new TeamAlertResult("Sent", "Off", "Sent"));
        }
    }

    private sealed class FakeBooks : IBooks
    {
        public string Slug { get; set; } = "falcon";
        public string? Fail { get; set; }
        public List<(DateOnly, DateOnly)> Asked { get; } = [];
        public bool Configured(string slug) => slug == Slug;
        public Task<BooksData> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
        {
            lock (Asked) Asked.Add((from, to));
            return Fail is null ? Task.FromResult(FinanceRulesTests.Books) : throw new BooksException(Fail);
        }
    }

    private sealed class FakeBoard : ITaskBoard
    {
        public string? Slug { get; set; } = "falcon";
        public VoiceException? Fail { get; set; }
        public bool FailAfterMaking { get; set; }
        public List<(string Title, string Notes, DateOnly? DueOn)> Made { get; } = [];
        public string? Workspace => Slug;
        public Task<BoardTask> CreateAsync(string title, string notes, DateOnly? dueOn, CancellationToken ct)
        {
            if (Fail is not null) throw Fail;
            lock (Made) Made.Add((title, notes, dueOn));
            return FailAfterMaking ? throw new VoiceException("Asana could not be reached.") : Task.FromResult(new BoardTask($"{Made.Count}", $"https://asana.test/{Made.Count}"));
        }
        public Task<BoardTask?> FindAsync(string reference, DateTime since, CancellationToken ct)
        {
            var i = Made.FindIndex(m => m.Notes.Contains(reference));
            return Task.FromResult(i < 0 ? null : new BoardTask($"{i + 1}", $"https://asana.test/{i + 1}"));
        }
    }

    private sealed class FakeFiles : IVoiceFiles
    {
        public VoiceException? Fail { get; set; }
        public List<string> Asked { get; } = [];
        public Task<byte[]> GetAsync(string fileId, CancellationToken ct)
        {
            lock (Asked) Asked.Add(fileId);
            return Fail is null ? Task.FromResult(new byte[] { 1, 2, 3 }) : throw Fail;
        }
    }
}
