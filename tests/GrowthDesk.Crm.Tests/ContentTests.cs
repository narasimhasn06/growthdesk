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

/// Day 33 against the real database, with a scripted AI, on Harbourline and a clock the tests set.
[Collection(CrmCollection.Name)]
public sealed class ContentTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test", Ben = "agent@growthdesk.test", Root = "/api/crm/w/harbourline/content", Week = "2040-01-09";
    private const string Post = """{"topic":"Light before photos","caption":"Open every curtain before the photos. Message us for a free valuation.","hashtags":["Home staging","Selling"]}""";
    private const string Video = """
        {"topic":"Three minutes to a brighter room","caption":"Which room would you start with?","hashtags":["Viewings"],
         "script":[{"seconds":3,"shot":"A dark room","say":"This room is hiding.","onScreen":"Too dark?"},{"seconds":12,"shot":"Curtains open","say":"Open the curtains and switch on the lamps.","onScreen":"Light first"}]}
        """;
    private static string Good(string prompt) => ScriptedChatClient.IsCheck(prompt) ? ScriptedChatClient.NothingWrong : prompt.Contains("Video: upright") ? Video : Post;

    [Fact]
    public async Task A_week_is_planned_once_and_written_by_the_worker()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        Assert.Equal(4, await t.Plan(ava));
        Assert.Equal(0, await t.Plan(ava));
        Assert.All(await t.Posts(ava), p => Assert.Equal("Waiting", p.GetProperty("status").GetString()));
        await Task.WhenAll(t.Work(), t.Work(), t.Work());
        var posts = await t.Posts(ava);
        Assert.Equal(["2040-01-09", "2040-01-11", "2040-01-12", "2040-01-14"], posts.Select(p => p.GetProperty("day").GetString()));
        Assert.All(posts, p => Assert.Equal(("Draft", "ai", JsonValueKind.Null), (S(p, "status"), S(p, "by"), p.GetProperty("problem").ValueKind)));
        Assert.Equal(2, posts.Single(p => S(p, "format") == "Video").GetProperty("script").GetArrayLength());
        Assert.Equal("#Homestaging #Selling", S(posts[0], "hashtags"));
        Assert.Equal(4, t.Chat.Prompts.Count(p => !ScriptedChatClient.IsCheck(p)));   // three workers, and nothing written twice
        Assert.Equal(4, t.Chat.Prompts.Count(ScriptedChatClient.IsCheck));
        // the topics so far: whoever takes the fourth post has finished one; the prompt that is sent last may have been written before that
        Assert.Contains(t.Chat.Prompts, p => !ScriptedChatClient.IsCheck(p) && p.Contains("Light before photos"));
        Assert.All(t.Chat.Prompts.Where(p => !ScriptedChatClient.IsCheck(p)), p => Assert.Contains("have their own posts this week", p));
        Assert.DoesNotContain(t.Chat.Prompts, p => p.Contains("example.com"));        // no customer in any prompt
    }

    [Fact]
    public async Task Slots_that_are_over_are_not_planned()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        t.Clock.Now = new(2040, 1, 11, 12, 30, 0, DateTimeKind.Utc);   // Wednesday, just after the 12 o'clock slot
        Assert.Equal(2, await t.Plan(ava));
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync(Root + "/plan", new { week = "2040-01-02" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PostAsJsonAsync(Root + "/plan", new { week = "2040-01-17" })).StatusCode);
        t.Clock.Now = new(2040, 1, 14, 20, 0, 0, DateTimeKind.Utc);
        Assert.Equal(HttpStatusCode.Conflict, (await ava.PostAsJsonAsync(Root + "/plan", new { week = Week })).StatusCode);
    }

    [Fact]
    public async Task An_invented_figure_gets_one_more_try_and_is_then_held_until_someone_edits_it()
    {
        await using var t = await Start(p => Good(p).Replace("Open every curtain", "Homes sell 37 days faster"));
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        var held = (await t.Posts(ava))[0];
        Assert.Equal("37 isn't in the facts about the business.", S(held, "problem"));
        Assert.Contains(t.Chat.Prompts, p => p.Contains("It can't be used: 37 isn't in the facts"));
        Assert.DoesNotContain(t.Chat.Prompts, p => ScriptedChatClient.IsCheck(p) && p.Contains("37 days"));   // no second model for a text that is out already
        Assert.Equal(HttpStatusCode.Conflict, (await t.Act(ava, held, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Edit(ava, held, S(held, "caption"))).StatusCode);   // nothing changed
        var edited = await Json(await t.Edit(ava, held, "Open every curtain before the photos."));
        Assert.Equal(("Draft", "ai, edited", JsonValueKind.Null), (S(edited, "status"), S(edited, "by"), edited.GetProperty("problem").ValueKind));
        Assert.Equal("Approved", S(await Json(await t.Act(ava, edited, "approve")), "status"));
    }

    [Fact]
    public async Task What_the_checker_finds_holds_the_draft()
    {
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p) && p.Contains("free valuation")
            ? """{"problems":[{"part":"caption","quote":"Message us","why":"The proof doesn't mention messages.","rule":1}]}""" : Good(p));
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        var held = (await t.Posts(ava))[0];
        Assert.Equal("“Message us”: The proof doesn't mention messages.", S(held, "problem"));
        Assert.Contains("Scripted", S(held, "checkedBy"));
    }

    [Fact]
    public async Task What_the_checker_finds_is_written_again_once_with_its_reason()
    {
        await using var t = await Start(p => ScriptedChatClient.IsCheck(p)
            ? p.Contains("The front desk") ? """{"problems":[{"part":"caption","quote":"The front desk","why":"The proof has no front desk.","rule":1}]}""" : ScriptedChatClient.NothingWrong
            : p.Contains("It can't be used") ? Good(p) : Good(p).Replace("Message us", "The front desk confirms").Replace("Which room", "The front desk asks: which room"));
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        Assert.All(await t.Posts(ava), p => Assert.Equal(JsonValueKind.Null, p.GetProperty("problem").ValueKind));
        Assert.Equal(4, t.Chat.Prompts.Count(p => p.Contains("It can't be used: “The front desk”: The proof has no front desk.")));
        Assert.Equal(8, t.Chat.Prompts.Count(ScriptedChatClient.IsCheck));   // the second text is checked too
    }

    [Fact]
    public async Task From_draft_to_posted_and_back()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        var seen = (await t.Posts(ava))[0];
        Assert.Equal(HttpStatusCode.Conflict, (await t.Act(ava, seen, "posted")).StatusCode);   // not approved
        var approved = await Json(await t.Act(ava, seen, "approve"));
        Assert.Equal("Approved", S(approved, "status"));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Edit(ava, seen, "An old page.")).StatusCode);   // someone looks at what it was before
        var edited = await Json(await t.Edit(ava, approved, "Lamps on, curtains open."));
        Assert.Equal(("Draft", JsonValueKind.Null), (S(edited, "status"), edited.GetProperty("decidedBy").ValueKind));   // the approval was for the old words
        var posted = await Json(await t.Act(ava, await Json(await t.Act(ava, edited, "approve")), "posted"));
        Assert.Equal("Posted", S(posted, "status"));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Edit(ava, posted, "Too late.")).StatusCode);
        var back = await Json(await t.Act(ava, posted, "reopen"));
        Assert.Equal("Approved", S(back, "status"));
        var skipped = await Json(await t.Act(ava, back, "skip"));
        Assert.Equal("Skipped", S(skipped, "status"));
        Assert.Equal(0, await t.Plan(ava));   // a skipped slot isn't planned again
        Assert.Equal("Draft", S(await Json(await t.Act(ava, skipped, "reopen")), "status"));
    }

    [Fact]
    public async Task Written_again_with_a_wish_and_the_old_text_stays_when_the_ai_fails()
    {
        var fail = false;
        await using var t = await Start(p => fail ? "throw" : Good(p));
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        var draft = (await t.Posts(ava))[0];
        var waiting = await Json(await t.Act(ava, draft, "rewrite", "Make it shorter"));
        Assert.Equal("Waiting", S(waiting, "status"));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Act(ava, waiting, "approve")).StatusCode);
        await t.Work();
        Assert.Contains(t.Chat.Prompts, p => p.Contains("<wish>Make it shorter\nThe text it is about:"));
        var again = (await t.Posts(ava))[0];
        fail = true;
        await t.Act(ava, again, "rewrite");
        await t.Work();
        var kept = (await t.Posts(ava))[0];
        Assert.Equal(("Draft", S(again, "caption")), (S(kept, "status"), S(kept, "caption")));
        Assert.Contains("Have it written again", S(kept, "note"));
    }

    [Fact]
    public async Task A_post_skipped_while_it_is_written_stays_skipped()
    {
        Run? run = null;
        HttpClient? ava = null;
        var once = 0;
        await using var t = await Start(p =>
        {
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                var first = run!.Posts(ava!).GetAwaiter().GetResult()[0];
                run.Act(ava!, first, "skip").GetAwaiter().GetResult().EnsureSuccessStatusCode();
            }
            return Good(p);
        });
        (run, ava) = (t, t.As(Admin, "Admin"));
        await t.Plan(ava);
        await t.Work();
        Assert.Equal(("Skipped", ""), (S((await t.Posts(ava))[0], "status"), S((await t.Posts(ava))[0], "caption")));
    }

    [Fact]
    public async Task A_write_that_was_cut_off_is_taken_again_after_five_minutes()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Db(db => db.ContentPosts.ExecuteUpdateAsync(u => u.SetProperty(p => p.ClaimedAt, t.Clock.Now).SetProperty(p => p.Attempts, 1)));
        await t.Work();
        Assert.All(await t.Posts(ava), p => Assert.Equal("Waiting", S(p, "status")));
        t.Clock.Now = t.Clock.Now.AddMinutes(6);
        await t.Work();
        Assert.All(await t.Posts(ava), p => Assert.Equal("Draft", S(p, "status")));
    }

    [Fact]
    public async Task With_ai_off_the_slots_are_planned_and_a_person_writes()
    {
        await using var t = await Start(Good, provider: "");
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        Assert.Empty(t.Chat.Prompts);
        var empty = (await t.Posts(ava))[0];
        Assert.Equal(("Draft", ""), (S(empty, "status"), S(empty, "caption")));
        Assert.StartsWith("AI is off", S(empty, "note"));
        Assert.Equal(HttpStatusCode.Conflict, (await t.Act(ava, empty, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await t.Act(ava, empty, "rewrite")).StatusCode);
        Assert.Equal("person", S(await Json(await t.Edit(ava, empty, "Written by hand.")), "by"));
    }

    [Fact]
    public async Task Only_managers_change_the_calendar_and_everyone_reads_it()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        await t.Work();
        var post = (await t.Posts(ava))[0];
        foreach (var client in new[] { t.As(Vera, "Viewer"), t.As(Ben, "Agent"), t.With(CrmFactory.ClaudeToken(Admin, "Admin", "harbourline", "write")) })
        {
            Assert.Equal(4, (await t.Posts(client)).Count);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Root + "/plan", new { week = Week })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Root + "/settings", new { facts = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await t.Edit(client, post, "No.")).StatusCode);
            foreach (var action in new[] { "approve", "posted", "skip", "reopen", "rewrite" })
                Assert.Equal(HttpStatusCode.Forbidden, (await t.Act(client, post, action)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await t.Act(ava, post, "publish")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ava.PostAsJsonAsync($"/api/crm/w/falcon/content/posts/{S(post, "id")}/approve", new { version = 1 })).StatusCode);   // another workspace's post
    }

    [Fact]
    public async Task The_rhythm_keeps_its_slots_ids_and_refuses_what_makes_no_sense()
    {
        await using var t = await Start(Good);
        var ava = t.As(Admin, "Admin");
        await t.Plan(ava);
        var slots = (await Json(await ava.GetAsync(Root))).GetProperty("slots").EnumerateArray().ToList();
        object Slot(JsonElement s, string? theme = null) => new { id = S(s, "id"), day = s.GetProperty("day").GetInt32(), hour = 18, channel = S(s, "channel"), format = S(s, "format"), language = "en", theme = theme ?? S(s, "theme") };
        Assert.Equal(HttpStatusCode.NoContent, (await ava.PutAsJsonAsync(Root + "/settings", new { slots = slots.Skip(1).Select(s => Slot(s)) })).StatusCode);
        Assert.Equal(0, await t.Plan(ava));                       // the same slots, only later in the day
        Assert.Equal(4, (await t.Posts(ava)).Count);              // the post of the slot that went stays
        Assert.Equal(HttpStatusCode.BadRequest, (await ava.PutAsJsonAsync(Root + "/settings", new { facts = "new", slots = new[] { Slot(slots[1], "x") } })).StatusCode);
        var after = await Json(await ava.GetAsync(Root));
        Assert.Equal(3, after.GetProperty("slots").GetArrayLength());
        Assert.StartsWith("Harbourline Estates sells", S(after, "facts"));   // a refused request changes nothing
    }

    // ---- helpers ----

    private static string S(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private async Task<Run> Start(Func<string, string> answer, string provider = "Scripted")
    {
        var run = new Run { Main = factory.Services, Chat = new ScriptedChatClient(provider, answer) };
        await run.Db(async db =>
        {
            await db.ContentPosts.ExecuteDeleteAsync();
            run.Slots = await db.ContentSlots.AsNoTracking().ToListAsync();
            return 0;
        });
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
        public List<ContentSlot> Slots { get; set; } = [];

        public Task Work() => Host.Services.GetRequiredService<ContentPasses>().RunAsync(default);
        public HttpClient As(string email, string role) => With(CrmFactory.TokenFor(email, role));
        public HttpClient With(string token)
        {
            var c = Host.CreateClient();
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return c;
        }

        public async Task<int> Plan(HttpClient c) => (await Json(await c.PostAsJsonAsync(Root + "/plan", new { week = Week }))).GetProperty("added").GetInt32();
        public async Task<List<JsonElement>> Posts(HttpClient c) => [.. (await Json(await c.GetAsync($"{Root}?week={Week}"))).GetProperty("posts").EnumerateArray()];
        public Task<HttpResponseMessage> Act(HttpClient c, JsonElement post, string action, string? wish = null) =>
            c.PostAsJsonAsync($"{Root}/posts/{S(post, "id")}/{action}", new { version = post.GetProperty("version").GetInt32(), wish });
        public Task<HttpResponseMessage> Edit(HttpClient c, JsonElement post, string caption) => c.PutAsJsonAsync($"{Root}/posts/{S(post, "id")}",
            new { version = post.GetProperty("version").GetInt32(), topic = S(post, "topic") is { Length: > 0 } topic ? topic : "By hand", caption, hashtags = S(post, "hashtags"), script = post.GetProperty("script") });

        public async Task<T> Db<T>(Func<CrmDb, Task<T>> work)
        {
            await using var scope = Main.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(await db.Workspaces.AsNoTracking().SingleAsync(w => w.Slug == "harbourline"), null, MemberRole.Manager);
            return await work(db);
        }

        /// Harbourline gets its rhythm back as it was before the test.
        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Db(async db =>
            {
                await db.ContentPosts.ExecuteDeleteAsync();
                await db.ContentSlots.ExecuteDeleteAsync();
                db.ContentSlots.AddRange(Slots);
                return await db.SaveChangesAsync();
            });
        }
    }

    private sealed class SetClock : TimeProvider
    {
        public DateTime Now { get; set; } = new(2040, 1, 5, 9, 0, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }
}
