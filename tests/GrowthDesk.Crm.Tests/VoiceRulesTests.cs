using System.Text.Json;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Voice;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Tests;

/// Day 32, without a database: what the AI is asked about a voice note, how its answer is read, what the bot replies, and Asana.
public sealed class VoiceRulesTests
{
    private static readonly DateOnly Tuesday = new(2026, 12, 29);

    [Fact]
    public void The_prompt_has_a_calendar_to_read_the_weekday_from()
    {
        var p = VoiceRules.Prompt("Harbourline Estates", Tuesday);
        Assert.Contains("Calendar: Tuesday 2026-12-29 (today), Wednesday 2026-12-30 (tomorrow), Thursday 2026-12-31, Friday 2027-01-01,", p);
    }

    [Theory]
    [InlineData("\"2027-01-01\"", "2027-01-01", false)]
    [InlineData("\"2026-12-29\"", "2026-12-29", false)]
    [InlineData("null", null, false)]
    [InlineData("\"2026-12-25\"", null, true)]     // passed
    [InlineData("\"2036-01-01\"", null, true)]     // too far
    [InlineData("\"next Friday\"", null, true)]    // no date
    public void A_date_that_cannot_be_right_is_left_out_and_said(string due, string? expected, bool note)
    {
        var h = VoiceRules.Read($$"""```json {"transcript":"Call the surveyor.","title":"Call  the surveyor","details":null,"due":{{due}}} ```""", Tuesday);
        Assert.Equal(("Call the surveyor", expected is null ? (DateOnly?)null : DateOnly.Parse(expected), note), (h!.Title, h.DueOn, h.Note is not null));
    }

    [Fact]
    public void No_words_means_no_task_and_a_broken_answer_is_no_answer()
    {
        Assert.Null(VoiceRules.Read("""{"transcript":"","title":"Buy milk","details":null,"due":null}""", Tuesday)!.Title);   // a title out of silence
        Assert.Null(VoiceRules.Read("""{"transcript":"Hello there","title":null}""", Tuesday)!.Title);
        Assert.Null(VoiceRules.Read("""{"title":"Buy milk"}""", Tuesday));
        Assert.Null(VoiceRules.Read("Sorry, I can't.", Tuesday));
        Assert.Null(VoiceRules.Read("{not json}", Tuesday));
        Assert.Equal(200, VoiceRules.Read($$"""{"transcript":"x","title":"{{new string('a', 500)}}"}""", Tuesday)!.Title!.Length);
    }

    [Fact]
    public void The_bot_says_what_it_heard_and_which_date_it_understood()
    {
        var v = new VoiceTask { Status = VoiceTaskStatus.Done, Title = "Call the surveyor", DueOn = new(2027, 1, 1), Transcript = "Call the surveyor on Friday.", AsanaUrl = "https://app.asana.com/1" };
        Assert.Equal("✅ Task made in Asana: Call the surveyor\nDue: Friday 1 January\nI heard: \"Call the surveyor on Friday.\"\nhttps://app.asana.com/1", VoiceRules.Reply(v));
        v.DueOn = null;
        Assert.Contains("\nDue: no date\n", VoiceRules.Reply(v));
        (v.Status, v.Note, v.Transcript) = (VoiceTaskStatus.Failed, "Asana answered 500.", null);
        Assert.Equal("⚠️ Your voice note is not in Asana. Asana answered 500.\nPlease add the task yourself, or say it again later.", VoiceRules.Reply(v));
    }

    [Fact]
    public async Task Gemini_gets_the_recording_and_Claude_refuses_it()
    {
        var m = new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 1, 2, 3 }, "audio/ogg"), new TextContent("Here it is.")]);
        Assert.Equal("""[{"inlineData":{"mimeType":"audio/ogg","data":"AQID"}},{"text":"Here it is."}]""", JsonSerializer.Serialize(GrowthDeskChatClient.GeminiParts(m)));
        Assert.Equal("""[{"text":"Hi"}]""", JsonSerializer.Serialize(GrowthDeskChatClient.GeminiParts(new(ChatRole.User, "Hi"))));
        var claude = new GrowthDeskChatClient(new Http(_ => throw new HttpRequestException("must not be called")),
            Options.Create(new GrowthDesk.Crm.Api.Scoring.AiOptions { Provider = "Claude", AnthropicApiKey = "k" }), Microsoft.Extensions.Logging.Abstractions.NullLogger<GrowthDeskChatClient>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => claude.GetResponseAsync([m]));
    }

    [Fact]
    public async Task Asana_gets_the_project_the_date_and_nothing_empty()
    {
        string? body = null, find = null;
        var asana = Asana(async r =>
        {
            if (r.Method == HttpMethod.Get) { find = r.RequestUri!.ToString(); return """{"data":[{"gid":"1","notes":"other"},{"gid":"2","notes":"x GrowthDesk voice note abc","permalink_url":"https://a/2"}]}"""; }
            Assert.Equal("Bearer pat", r.Headers.Authorization!.ToString());
            body = await r.Content!.ReadAsStringAsync();
            return """{"data":{"gid":"42","permalink_url":"https://app.asana.com/42"}}""";
        });
        Assert.Equal(new BoardTask("42", "https://app.asana.com/42"), await asana.CreateAsync("Call", "Notes", new(2027, 1, 1), default));
        Assert.Equal("""{"data":{"name":"Call","notes":"Notes","projects":["99"],"assignee":"me","due_on":"2027-01-01"},"options":{"fields":["permalink_url"]}}""", body);
        await asana.CreateAsync("Call", "Notes", null, default);
        Assert.DoesNotContain("due_on", body);
        Assert.Equal("2", (await asana.FindAsync("GrowthDesk voice note abc", new DateTime(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc), default))!.Id);
        Assert.Contains("project=99&modified_since=2026-12-29T08:00:00Z", find);
        Assert.Equal("harbourline", asana.Workspace);
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(404, false)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    public async Task A_wrong_setting_is_not_tried_again_a_busy_Asana_is(int status, bool again) =>
        Assert.Equal(again, (await Assert.ThrowsAsync<VoiceException>(() => Asana(_ => Task.FromResult("{}"), status).CreateAsync("a", "b", null, default))).Again);

    private static AsanaClient Asana(Func<HttpRequestMessage, Task<string>> answer, int status = 200) =>
        new(new Http(answer, status), Options.Create(new AsanaOptions { AccessToken = "pat", ProjectId = "99" }));

    private sealed class Http(Func<HttpRequestMessage, Task<string>> answer, int status = 200) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            new((System.Net.HttpStatusCode)status) { Content = new StringContent(await answer(request)) };
    }
}
