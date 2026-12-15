using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Scoring;

/// Starting rules for each demo workspace, and a short general set for any other workspace.
/// Managers change them on the Scoring page; these only fill an empty workspace once.
public static class DefaultRules
{
    private sealed record R(ScoreRuleKind Kind, string Value, int Points, string Label);

    public static List<ScoringRule> For(string slug) =>
        (slug switch
        {
            "harbourline" => Harbourline,
            "northpaw" => Northpaw,
            "falcon" => Falcon,
            _ => General,
        }).Select((r, i) => new ScoringRule { Kind = r.Kind, Value = r.Value, Points = r.Points, Label = r.Label, Position = i })
          .ToList();

    // Property: sellers and valuations are where the fees are; speed matters.
    private static readonly R[] Harbourline =
    [
        new(ScoreRuleKind.HasTag, "seller", 20, "Wants to sell"),
        new(ScoreRuleKind.SourceContains, "valuation|quiz", 20, "Valuation quiz or request"),
        new(ScoreRuleKind.NotesContain, "valuation|value my|worth", 15, "Asked for a valuation"),
        new(ScoreRuleKind.NotesContain, "asap|this month|this weekend|0-3 months|urgent", 15, "Wants to move soon"),
        new(ScoreRuleKind.SourceContains, "zillow|referral|past client", 15, "Portal or referral"),
        new(ScoreRuleKind.HasTag, "chain-free", 10, "Chain-free"),
        new(ScoreRuleKind.ValueAtLeast, "400000", 15, "Property £400k+"),
        new(ScoreRuleKind.HasPhone, "", 10, "Gave a phone number"),
        new(ScoreRuleKind.CreatedWithinDays, "2", 10, "New in the last 2 days"),
        new(ScoreRuleKind.HasTag, "tenant", -10, "Tenant enquiry"),
    ];

    // Wholesale pet treats: stockists with real order sizes.
    private static readonly R[] Northpaw =
    [
        new(ScoreRuleKind.HasTag, "stockist", 15, "Stockist"),
        new(ScoreRuleKind.ValueAtLeast, "1000", 20, "Order $1,000+"),
        new(ScoreRuleKind.SourceContains, "trade show|referral|website form", 15, "Trade show, referral or form"),
        new(ScoreRuleKind.NotesContain, "wholesale|bulk|stock|samples", 15, "Asked about wholesale"),
        new(ScoreRuleKind.HasTag, "vet", 10, "Vet clinic"),
        new(ScoreRuleKind.HasTag, "boutique", 10, "Boutique"),
        new(ScoreRuleKind.HasEmail, "", 5, "Gave an email"),
        new(ScoreRuleKind.HasPhone, "", 5, "Gave a phone number"),
        new(ScoreRuleKind.CreatedWithinDays, "3", 10, "New in the last 3 days"),
        new(ScoreRuleKind.HasTag, "customer", -15, "Retail customer, not a stockist"),
    ];

    // Sports academy: parents who want a trial, reached on WhatsApp.
    private static readonly R[] Falcon =
    [
        new(ScoreRuleKind.NotesContain, "trial|register|sign up|تجربة|تسجيل", 20, "Asked for a trial or registration"),
        new(ScoreRuleKind.SourceContains, "whatsapp|referral|walk-in", 15, "WhatsApp, referral or walk-in"),
        new(ScoreRuleKind.HasTag, "parent", 10, "Parent"),
        new(ScoreRuleKind.ValueAtLeast, "1000", 15, "Term fee AED 1,000+"),
        new(ScoreRuleKind.HasPhone, "", 15, "Gave a phone number"),
        new(ScoreRuleKind.CreatedWithinDays, "2", 15, "New in the last 2 days"),
        new(ScoreRuleKind.NotesContain, "renewal|renew", 10, "Renewal"),
    ];

    private static readonly R[] General =
    [
        new(ScoreRuleKind.HasPhone, "", 15, "Gave a phone number"),
        new(ScoreRuleKind.HasEmail, "", 10, "Gave an email"),
        new(ScoreRuleKind.ValueAtLeast, "1", 15, "Has a value"),
        new(ScoreRuleKind.CreatedWithinDays, "2", 20, "New in the last 2 days"),
        new(ScoreRuleKind.SourceContains, "referral", 15, "Referral"),
    ];
}
