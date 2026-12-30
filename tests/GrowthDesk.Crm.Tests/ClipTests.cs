using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 34 against the real database, with a scripted AI, on Northpaw.
[Collection(CrmCollection.Name)]
public sealed class ClipTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Demo = "demo@growthdesk.test", Cara = "cara@growthdesk.test", Root = "/api/crm/w/northpaw/content";

    /// Twelve sentences of ten seconds each.
    private static readonly string Srt = string.Join("\n\n", Enumerable.Range(0, 12).Select(i =>
        $"{i + 1}\n00:{i * 10 / 60:00}:{i * 10 % 60:00},000 --> 00:{(i * 10 + 10) / 60:00}:{(i * 10 + 10) % 60:00},000\nSentence number {i + 1} is about lots."));

    private static string Pick(int from, int to, string hook = "Which lot goes first?", string title = "Lots, explained") =>
        $$"""{"from":{{from}},"to":{{to}},"title":"{{title}}","hook":"{{hook}}","caption":"How lots work.","hashtags":["Pet food","Stock"],"why":"One idea."}""";
    private static string Picks(params string[] picks) => $$"""{"clips":[{{string.Join(',', picks)}}]}""";
    private static string Good(string prompt) => ScriptedChatClient.IsCheck(prompt) ? ScriptedChatClient.NothingWrong : Picks(Pick(2, 4), Pick(6, 9, title: "More lots"));

    [Fact]
    public async Task A_video_gets_its_clips_from_the_worker_once()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        var id = await t.Add(ava);
        Assert.Equal("Waiting", S((await t.Video(ava, id)).GetProperty("video"), "status"));
        await Task.WhenAll(t.Work(), t.Work(), t.Work());
        var v = await t.Video(ava, id);
        Assert.Equal(("Ready", 120), (S(v.GetProperty("video"), "status"), v.GetProperty("video").GetProperty("seconds").GetInt32()));
        Assert.Equal(12, v.GetProperty("lines").GetArrayLength());
        var clips = Clips(v);
        Assert.Equal([(2, 4, 30.0), (6, 9, 40.0)], clips.Select(c => (N(c, "from"), N(c, "to"), c.GetProperty("seconds").GetDouble())));
        Assert.All(clips, c => Assert.Equal(("Draft", "ai", JsonValueKind.Null), (S(c, "status"), S(c, "by"), c.GetProperty("problem").ValueKind)));
        Assert.Equal("#Petfood #Stock", S(clips[0], "hashtags"));
        Assert.Single(t.Chat.Prompts, p => !ScriptedChatClient.IsCheck(p));   // three workers, one call
        var checks = t.Chat.Prompts.Where(ScriptedChatClient.IsCheck).ToList();
        Assert.Equal(2, checks.Count);
        Assert.Contains("Sentence number 3 is about lots.", checks[0]);
        Assert.DoesNotContain("Sentence number 5 is about lots.", checks[0]);   // the proof is what this clip says, not the whole video
    }

    [Fact]
    public async Task A_cut_is_repaired_or_gets_one_more_try_and_the_good_picks_stay()
    {
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p) ? ScriptedChatClient.NothingWrong
            : p.Contains("can't be used") ? Picks(Pick(3, 5), Pick(9, 11)) : Picks(Pick(2, 4), Pick(6, 6), Pick(1, 12), Pick(20, 22)));
        var v = await t.Added(t.As(Admin, "Admin"));
        Assert.Equal([(2, 4), (6, 7), (9, 11)], Clips(v).Select(c => (N(c, "from"), N(c, "to"))));   // 6 grew by a sentence; 3 to 5 overlaps with one that was kept
        var second = t.Chat.Prompts.Single(p => p.Contains("can't be used"));
        Assert.Contains("Sentences 1 to 12: It overlaps with another clip.", second);
        Assert.Contains("Sentences 20 to 22: Choose sentences between 1 and 12", second);
        Assert.Contains("keep away from them: 2 to 4, 6 to 7", second);
    }

    [Fact]
    public async Task A_hook_that_repeats_the_first_sentence_is_asked_for_again_but_does_not_cost_the_clip()
    {
        var better = true;
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p) ? ScriptedChatClient.NothingWrong
            : p.Contains("can't be used") ? better ? Picks(Pick(2, 4, hook: "Why number the lots?")) : Picks() : Picks(Pick(2, 4, hook: "Sentence number 2: lots"), Pick(6, 9)));
        var ava = t.As(Admin, "Admin");
        Assert.Equal(["Why number the lots?", "Which lot goes first?"], Clips(await t.Added(ava)).Select(c => S(c, "hook")));
        better = false;   // the second answer is empty: the plain hook is better than no clip
        var plain = Clips(await t.Added(ava));
        Assert.Equal([("Sentence number 2: lots", JsonValueKind.Null), ("Which lot goes first?", JsonValueKind.Null)], plain.Select(c => (S(c, "hook"), c.GetProperty("problem").ValueKind)));
    }

    [Fact]
    public async Task Too_few_clips_are_asked_for_once_more()
    {
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p) ? ScriptedChatClient.NothingWrong : p.Contains("Give 1 more") ? Picks(Pick(8, 10)) : Picks(Pick(2, 4)));
        Assert.Equal([2, 8], Clips(await t.Added(t.As(Admin, "Admin"))).Select(c => N(c, "from")));
        Assert.Equal(2, t.Chat.Prompts.Count(p => !ScriptedChatClient.IsCheck(p)));
    }

    [Fact]
    public async Task Words_that_go_too_far_hold_the_clip_until_someone_edits_it()
    {
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p) ? ScriptedChatClient.NothingWrong : Picks(Pick(2, 4, hook: "Sales up 37%")));
        var ava = t.As(Admin, "Admin");
        var held = Clips(await t.Added(ava)).Single();
        Assert.Equal("37 isn't in what the clip says.", S(held, "problem"));
        Assert.Empty(t.Chat.Prompts.Where(ScriptedChatClient.IsCheck));   // no second model for words that are out already
        Assert.Equal(HttpStatusCode.Conflict, (await t.Act(ava, held, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Edit(ava, held, S(held, "hook"))).StatusCode);   // nothing changed
        var edited = await Json(await t.Edit(ava, held, "Which lot first?"));
        Assert.Equal(("ai, edited", JsonValueKind.Null), (S(edited, "by"), edited.GetProperty("problem").ValueKind));
        Assert.Equal("Approved", S(await Json(await t.Act(ava, edited, "approve")), "status"));
    }

    [Fact]
    public async Task What_the_checker_finds_holds_only_that_clip()
    {
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p) && p.Contains("More lots")
            ? """{"problems":[{"part":"caption","quote":"More lots","why":"The clip doesn't say more.","rule":1}]}""" : Good(p));
        var clips = Clips(await t.Added(t.As(Admin, "Admin")));
        Assert.Equal(JsonValueKind.Null, clips[0].GetProperty("problem").ValueKind);
        Assert.Equal("“More lots”: The clip doesn't say more.", S(clips[1], "problem"));
    }

    [Fact]
    public async Task From_draft_to_posted_and_an_edit_takes_the_approval_away()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        var v = await t.Added(ava);
        var id = S(v.GetProperty("video"), "id");
        var seen = Clips(v)[0];
        Assert.Equal(HttpStatusCode.Conflict, (await ava.GetAsync($"{Root}/videos/{id}/cutlist")).StatusCode);   // nothing approved
        var approved = await Json(await t.Act(ava, seen, "approve"));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Edit(ava, seen, "An old page")).StatusCode);
        var edited = await Json(await t.Edit(ava, approved, "Moved", from: 1, to: 3));
        Assert.Equal(("Draft", 1, JsonValueKind.Null), (S(edited, "status"), N(edited, "from"), edited.GetProperty("decidedBy").ValueKind));
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Edit(ava, edited, "Too long", from: 1, to: 12)).StatusCode);
        var posted = await Json(await t.Act(ava, await Json(await t.Act(ava, edited, "approve")), "posted"));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Edit(ava, posted, "Too late")).StatusCode);
        var back = await Json(await t.Act(ava, posted, "reopen"));
        Assert.Equal("Approved", S(back, "status"));

        var list = await Json(await t.As(Demo, "Viewer").GetAsync($"{Root}/videos/{id}/cutlist"));
        Assert.Equal(("growthdesk-cutlist", 1, 120), (S(list, "kind"), N(list, "format"), N(list, "seconds")));
        var cut = list.GetProperty("clips").EnumerateArray().Single();   // the other one isn't approved
        Assert.Equal(("01-lots-explained", 1, 3, "Moved"), (S(cut, "name"), N(cut, "from"), N(cut, "to"), S(cut, "hook")));
        Assert.Equal(12, list.GetProperty("sentences").GetArrayLength());   // all of them: the clip maker lines up the whole video
        Assert.Equal((10.0, 20.0), (list.GetProperty("sentences")[1].GetProperty("start").GetDouble(), list.GetProperty("sentences")[1].GetProperty("end").GetDouble()));
        Assert.Equal("Skipped", S(await Json(await t.Act(ava, back, "skip")), "status"));
    }

    [Fact]
    public async Task Choosing_again_replaces_only_the_ais_untouched_drafts()
    {
        var fail = false;
        await using var t = await Start(p => fail ? "throw" : p.Contains("taken; keep away") && !ScriptedChatClient.IsCheck(p) ? Picks(Pick(10, 12, title: "New")) : Good(p));
        var ava = t.As(Admin, "Admin");
        var v = await t.Added(ava);
        await Json(await t.Act(ava, Clips(v)[0], "approve"));
        var id = S(v.GetProperty("video"), "id");
        async Task<HttpStatusCode> Again(JsonElement seen) =>
            (await ava.PostAsJsonAsync($"{Root}/videos/{id}/pick", new { version = N(seen.GetProperty("video"), "version"), wish = "More about recalls" })).StatusCode;
        Assert.Equal(HttpStatusCode.NoContent, await Again(v));
        Assert.Equal(HttpStatusCode.Conflict, await Again(v));                          // an old page
        Assert.Equal(HttpStatusCode.Conflict, await Again(await t.Video(ava, id)));     // choosing already
        await t.Work();
        Assert.Contains(t.Chat.Prompts, p => p.Contains("<wish>More about recalls</wish>") && p.Contains("keep away from them: 2 to 4"));
        var after = await t.Video(ava, id);
        Assert.Equal([(2, "Approved"), (10, "Draft")], Clips(after).Select(c => (N(c, "from"), S(c, "status"))));
        fail = true;
        await Again(after);
        await t.Work();
        var kept = await t.Video(ava, id);
        Assert.Equal(2, Clips(kept).Count);                                              // the drafts from before stay
        Assert.Contains("Have it choose again", S(kept.GetProperty("video"), "note"));
    }

    [Fact]
    public async Task With_ai_off_a_person_chooses_the_sentences()
    {
        await using var t = await Start(Good, provider: "");
        var ava = t.As(Admin, "Admin");
        var v = await t.Added(ava);
        var id = S(v.GetProperty("video"), "id");
        Assert.Empty(t.Chat.Prompts);
        Assert.Empty(Clips(v));
        Assert.StartsWith("AI is off", S(v.GetProperty("video"), "note"));
        Assert.Equal(HttpStatusCode.Conflict, (await ava.PostAsJsonAsync($"{Root}/videos/{id}/pick", new { version = N(v.GetProperty("video"), "version") })).StatusCode);
        object Body(int from, int to, string hook) => new { from, to, title = "By hand", hook, caption = "Mine.", hashtags = "" };
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync($"{Root}/videos/{id}/clips", Body(1, 1, "Hook"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync($"{Root}/videos/{id}/clips", Body(1, 2, ""))).StatusCode);
        var mine = await Json(await ava.PostAsJsonAsync($"{Root}/videos/{id}/clips", Body(1, 2, "Hook")));
        Assert.Equal(("person", "Draft"), (S(mine, "by"), S(mine, "status")));
    }

    [Fact]
    public async Task A_video_removed_while_the_ai_reads_stays_removed()
    {
        Run? run = null;
        HttpClient? ava = null;
        await using var t = await Start(p =>
        {
            if (!ScriptedChatClient.IsCheck(p)) run!.RemoveAll(ava!).GetAwaiter().GetResult();
            return Good(p);
        });
        (run, ava) = (t, t.As(Admin, "Admin"));
        var id = await t.Add(ava);
        await t.Work();
        Assert.Equal(HttpStatusCode.NotFound, (await ava.GetAsync($"{Root}/videos/{id}")).StatusCode);
        Assert.Equal(0, await t.Db(db => db.Clips.CountAsync()));
    }

    [Fact]
    public async Task A_choice_that_was_cut_off_is_taken_again_after_five_minutes()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        var id = await t.Add(ava);
        await t.Db(db => db.ClipVideos.ExecuteUpdateAsync(u => u.SetProperty(v => v.ClaimedAt, t.Clock.Now).SetProperty(v => v.Attempts, 1)));
        await t.Work();
        Assert.Equal("Waiting", S((await t.Video(ava, id)).GetProperty("video"), "status"));
        t.Clock.Now = t.Clock.Now.AddMinutes(6);
        await t.Work();
        Assert.Equal(2, Clips(await t.Video(ava, id)).Count);
    }

    [Fact]
    public async Task Only_managers_change_clips_and_everyone_reads_them()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        var v = await t.Added(ava);
        var id = S(v.GetProperty("video"), "id");
        var clip = Clips(v)[0];
        foreach (var client in new[] { t.As(Demo, "Viewer"), t.As(Cara, "Agent"), t.With(CrmFactory.ClaudeToken(Admin, "Admin", "northpaw", "write")) })
        {
            Assert.Equal(1, (await Json(await client.GetAsync(Root + "/videos"))).GetProperty("videos").GetArrayLength());
            Assert.Equal(2, Clips(await t.Video(client, id)).Count);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Root + "/videos", new { title = "x", subtitles = Srt })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Root}/videos/{id}/pick", new { version = 2 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Root}/videos/{id}/clips", new { from = 1, to = 2 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{Root}/videos/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await t.Edit(client, clip, "No")).StatusCode);
            foreach (var action in new[] { "approve", "posted", "skip", "reopen" }) Assert.Equal(HttpStatusCode.Forbidden, (await t.Act(client, clip, action)).StatusCode);
        }
        // another workspace's video and clip
        Assert.Equal(HttpStatusCode.NotFound, (await ava.GetAsync($"/api/crm/w/falcon/content/videos/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ava.PostAsJsonAsync($"/api/crm/w/falcon/content/clips/{S(clip, "id")}/approve", new { version = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync(Root + "/videos", new { title = "x", subtitles = "no times" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync(Root + "/videos", new { title = " ", subtitles = Srt })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ava.DeleteAsync($"{Root}/videos/{id}")).StatusCode);
    }

    // ---- helpers ----

    private static string S(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
    private static int N(JsonElement e, string name) => e.GetProperty(name).GetInt32();
    private static List<JsonElement> Clips(JsonElement video) => [.. video.GetProperty("clips").EnumerateArray()];

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private async Task<Run> Start(Func<string, string> answer, string provider = "Scripted")
    {
        var run = new Run { Main = factory.Services, Chat = new ScriptedChatClient(provider, answer) };
        await run.Db(db => db.ClipVideos.ExecuteDeleteAsync());
        run.Host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(run.Clock);
            s.AddSingleton<IChatClient>(run.Chat);
        }));
        return run;
    }

    private sealed class Run : IAsyncDisposable
    {
        public required IServiceProvider Main { get; init; }
        public required ScriptedChatClient Chat { get; init; }
        public WebApplicationFactory<Program> Host { get; set; } = null!;
        public SetClock Clock { get; } = new();

        public Task Work() => Host.Services.GetRequiredService<ContentPasses>().RunAsync(default);
        public HttpClient As(string email, string role) => With(CrmFactory.TokenFor(email, role));
        public HttpClient With(string token)
        {
            var c = Host.CreateClient();
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return c;
        }

        public async Task<string> Add(HttpClient c) => S(await Json(await c.PostAsJsonAsync(Root + "/videos", new { title = "A walk through the lots", subtitles = Srt })), "id");
        public async Task<JsonElement> Video(HttpClient c, string id) => await Json(await c.GetAsync($"{Root}/videos/{id}"));
        public async Task<JsonElement> Added(HttpClient c)
        {
            var id = await Add(c);
            await Work();
            return await Video(c, id);
        }

        public Task<int> RemoveAll(HttpClient _) => Db(db => db.ClipVideos.ExecuteDeleteAsync());
        public Task<HttpResponseMessage> Act(HttpClient c, JsonElement clip, string action) => c.PostAsJsonAsync($"{Root}/clips/{S(clip, "id")}/{action}", new { version = N(clip, "version") });
        public Task<HttpResponseMessage> Edit(HttpClient c, JsonElement clip, string hook, int? from = null, int? to = null) => c.PutAsJsonAsync($"{Root}/clips/{S(clip, "id")}",
            new { version = N(clip, "version"), from = from ?? N(clip, "from"), to = to ?? N(clip, "to"), title = S(clip, "title"), hook, caption = S(clip, "caption"), hashtags = S(clip, "hashtags") });

        public async Task<T> Db<T>(Func<CrmDb, Task<T>> work)
        {
            await using var scope = Main.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(await db.Workspaces.AsNoTracking().SingleAsync(w => w.Slug == "northpaw"), null, MemberRole.Manager);
            return await work(db);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Db(db => db.ClipVideos.ExecuteDeleteAsync());
        }
    }

    private sealed class SetClock : TimeProvider
    {
        public DateTime Now { get; set; } = new(2040, 1, 5, 9, 0, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }
}
