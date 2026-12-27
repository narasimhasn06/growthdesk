using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GrowthDesk.Crm.Api.Ai;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 29, no database: which AI reply an answer, a booking or a sale is counted for.
public sealed class AiOutcomeRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Priya = Guid.NewGuid(), Dan = Guid.NewGuid();

    private static OutcomeDraft Draft(Guid contact, double daysAgo, bool sent = true, DraftStatus status = DraftStatus.Approved) =>
        new(contact, contact, Now.AddDays(-daysAgo).AddMinutes(-5), status, sent ? Now.AddDays(-daysAgo) : null);

    private static OutcomeEvent[] On(Guid contact, params double[] daysAgo) => [.. daysAgo.Select(d => new OutcomeEvent(contact, Now.AddDays(-d), 1000))];

    [Fact]
    public void A_booking_and_a_sale_count_once_for_the_last_reply_before_them()
    {
        var r = AiOutcomeRules.Credit([Draft(Priya, 6), Draft(Priya, 3), Draft(Dan, 3)], On(Priya, 5, 2, 1), On(Priya, 2), On(Priya, 4));
        Assert.Equal([true, true, false], r.Select(x => x.Answered));
        Assert.Equal([0, 1, 0], r.Select(x => x.Bookings));
        Assert.Equal([1, 0, 0], r.Select(x => x.Won));
        Assert.Equal(1000, r[0].WonValue);
    }

    [Fact]
    public void What_came_before_the_reply_or_long_after_it_does_not_count()
    {
        var r = Assert.Single(AiOutcomeRules.Credit([Draft(Priya, 20)], On(Priya, 21), On(Priya, 5.9), On(Priya, 0)));
        Assert.Equal((false, 0, 0), (r.Answered, r.Bookings, r.Won));
        Assert.Equal(1, Assert.Single(AiOutcomeRules.Credit([Draft(Priya, 20)], [], On(Priya, 6), [])).Bookings);   // the 14th day
    }

    [Fact]
    public void A_reply_that_was_never_sent_earns_nothing()
    {
        var r = Assert.Single(AiOutcomeRules.Credit([Draft(Priya, 3, sent: false, DraftStatus.Rejected)], On(Priya, 1), On(Priya, 1), On(Priya, 1)));
        Assert.Equal(("Rejected", false, false, 0, 0), (r.Status, r.Sent, r.Answered, r.Bookings, r.Won));
    }
}

/// Day 29 against the real database: the endpoint the agents service reads its scores from.
[Collection(CrmCollection.Name)]
public sealed class AgentOutcomeTests(CrmFactory factory)
{
    private const string Url = "/api/crm/w/harbourline/agents/outcomes?days=7";

    [Fact]
    public async Task A_sent_reply_is_shown_with_the_answer_the_booking_and_the_sale_after_it_and_no_name()
    {
        var id = await Seed();
        var res = await factory.As("admin@growthdesk.test", "Admin").GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Olive", text);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal((7, "GBP", 14), (body.GetProperty("days").GetInt32(), body.GetProperty("currency").GetString(), body.GetProperty("creditDays").GetInt32()));

        var mine = body.GetProperty("replies").EnumerateArray().Where(r => r.GetProperty("conversationId").GetGuid() == id).ToList();
        Assert.Equal(2, mine.Count);   // not the one of last month, and not the call's follow-up
        var sent = mine.Single(r => r.GetProperty("sent").GetBoolean());
        Assert.Equal("Edited", sent.GetProperty("status").GetString());
        Assert.True(sent.GetProperty("answered").GetBoolean());
        Assert.Equal((1, 1, 250000m), (sent.GetProperty("bookings").GetInt32(), sent.GetProperty("won").GetInt32(), sent.GetProperty("wonValue").GetDecimal()));
        var blocked = mine.Single(r => !r.GetProperty("sent").GetBoolean());
        Assert.Equal((false, 0), (blocked.GetProperty("answered").GetBoolean(), blocked.GetProperty("bookings").GetInt32()));
    }

    [Fact]
    public async Task A_viewer_may_read_it_a_seat_sees_its_own_customers_and_a_stranger_nothing()
    {
        var id = await Seed();
        Assert.Contains(id.ToString(), await (await factory.As("viewer@growthdesk.test", "Viewer").GetAsync(Url)).Content.ReadAsStringAsync());
        var ben = await factory.As("agent@growthdesk.test", "Agent").GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, ben.StatusCode);
        Assert.DoesNotContain(id.ToString(), await ben.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await factory.As("nobody@growthdesk.test", "Agent").GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Url)).StatusCode);
    }

    /// A new customer who wrote, got an AI reply two days ago, and then answered, booked and bought.
    private async Task<Guid> Seed()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Slug == "harbourline");
        scope.ServiceProvider.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
        var now = DateTime.UtcNow;
        var contact = new Contact { FirstName = "Olive", LastName = "Day29", Phone = $"+447700{Random.Shared.Next(100000, 899999)}", CreatedAt = now, UpdatedAt = now };
        var thread = new Conversation { ContactId = contact.Id, CreatedAt = now.AddDays(-3), LastMessageAt = now, LastChannel = MessageChannel.Sms };
        db.AddRange(contact, thread);

        InboxMessage Message(double daysAgo, MessageDirection direction, MessageStatus status)
        {
            var m = new InboxMessage { ConversationId = thread.Id, ContactId = contact.Id, Direction = direction, Channel = MessageChannel.Sms,
                Body = "Hello", Status = status, At = now.AddDays(-daysAgo), By = "Test" };
            db.Add(m);
            return m;
        }
        ReplyDraft Draft(double daysAgo, DraftStatus status, Guid? forMessage, Guid? sent = null)
        {
            var d = new ReplyDraft { ConversationId = thread.Id, ContactId = contact.Id, ForMessageId = forMessage, Channel = MessageChannel.Sms,
                Body = "Hello Olive", Status = status, CreatedAt = now.AddDays(-daysAgo), SentMessageId = sent };
            db.Add(d);
            return d;
        }
        var asked = Message(3, MessageDirection.In, MessageStatus.Received);
        Draft(2.1, DraftStatus.Edited, asked.Id, Message(2, MessageDirection.Out, MessageStatus.Sent).Id);
        Message(1.5, MessageDirection.In, MessageStatus.Received);
        Draft(1.1, DraftStatus.Approved, asked.Id, Message(1, MessageDirection.Out, MessageStatus.Blocked).Id);
        Draft(20, DraftStatus.Rejected, asked.Id);
        Draft(1, DraftStatus.Superseded, null);

        // A start no other test or demo booking uses: only one booking may start at a time
        db.Add(new Booking { ContactId = contact.Id, Title = "Property valuation", Minutes = 60, Status = BookingStatus.Booked, By = "Test",
            StartsAt = new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Random.Shared.Next(100_000_000)), CreatedAt = now.AddDays(-1.4) });
        var stage = await db.Stages.AsNoTracking().FirstAsync(s => s.Kind == StageKind.Won);
        db.Add(new Lead { ContactId = contact.Id, PipelineId = stage.PipelineId, StageId = stage.Id, Title = "Flat", Value = 250_000,
            CreatedAt = now.AddDays(-3), UpdatedAt = now, StageChangedAt = now.AddDays(-1.2) });
        await db.SaveChangesAsync();
        return thread.Id;
    }
}
