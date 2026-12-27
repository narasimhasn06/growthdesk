using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Ai;

/// A suggested reply, as far as the score needs it. SentAt: when it left as a message; null when it never did.
public sealed record OutcomeDraft(Guid ConversationId, Guid ContactId, DateTime CreatedAt, DraftStatus Status, DateTime? SentAt);

/// Something a customer did: wrote back, booked, or bought (Value).
public sealed record OutcomeEvent(Guid ContactId, DateTime At, decimal Value = 0);

/// What came after one suggested reply. No name and no text: the agents service only counts these.
public sealed record AiReplyOutcome(Guid ConversationId, DateTime CreatedAt, string Status, bool Sent, bool Answered, int Bookings, int Won,
    decimal WonValue);

/// Day 29: which AI reply a customer's answer, booking or sale is counted for (ADR 0012). Each one counts once: for the last AI
/// reply sent to that contact before it, and only within CreditDays. That is what came after a reply, not what it caused.
public static class AiOutcomeRules
{
    public const int CreditDays = 14;

    public static IReadOnlyList<AiReplyOutcome> Credit(IReadOnlyList<OutcomeDraft> drafts, IEnumerable<OutcomeEvent> answers,
        IEnumerable<OutcomeEvent> bookings, IEnumerable<OutcomeEvent> won)
    {
        var sent = drafts.Where(d => d.SentAt is not null).ToLookup(d => d.ContactId);
        ILookup<OutcomeDraft, OutcomeEvent> ByReply(IEnumerable<OutcomeEvent> events) =>
            events.Select(e => (Event: e, Reply: LastBefore(sent[e.ContactId], e.At))).Where(x => x.Reply is not null)
                .ToLookup(x => x.Reply!, x => x.Event);

        var (answered, booked, bought) = (ByReply(answers), ByReply(bookings), ByReply(won));
        return drafts.Select(d => new AiReplyOutcome(d.ConversationId, d.CreatedAt, d.Status.ToString(), d.SentAt is not null,
            answered[d].Any(), booked[d].Count(), bought[d].Count(), bought[d].Sum(e => e.Value))).ToList();
    }

    private static OutcomeDraft? LastBefore(IEnumerable<OutcomeDraft> sent, DateTime at) =>
        sent.Where(d => d.SentAt <= at && d.SentAt >= at.AddDays(-CreditDays)).MaxBy(d => d.SentAt);
}
