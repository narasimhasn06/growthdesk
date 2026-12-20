using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Commerce;

/// Day 21: why a discount was suggested. Expiring: units in lots that won't sell before their best-before date. Overstock: more
/// than DiscountRules.OverstockDays of stock at the current pace. Slowing: sales in the last 30 days at most half the 30 before.
public enum SuggestionKind { Expiring, Overstock, Slowing }

/// Day 21: Pending waits for a manager. Live: approved and created in Shopify. Manual: approved, to be created by hand in Shopify
/// (no Admin API, or a sample). Rejected: turned down; the product rests for DiscountRules.RestDays.
public enum SuggestionStatus { Pending, Live, Manual, Rejected }

/// Day 21: a discount code GrowthDesk suggests for one product, from its sales, stock and lots. The rules find it and set the
/// percentage; the AI (when on) writes the reason and the customer line and may move the percentage a little; nothing reaches
/// the store until a manager approves it.
public sealed class DiscountSuggestion : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ProductId { get; set; }
    public long ProductExternalId { get; set; }
    public string ProductTitle { get; set; } = "";
    public SuggestionKind Kind { get; set; }
    public int Percent { get; set; }
    public int Days { get; set; }
    public string Code { get; set; } = "";              // unique per workspace, and never a rep's code
    public string Reason { get; set; } = "";            // for the team: why, from the numbers
    public string Pitch { get; set; } = "";             // for customers: one line with the code

    // the numbers it was found from
    public int Stock { get; set; }
    public int Sold30 { get; set; }
    public int SoldPrev30 { get; set; }
    public int ExpiringUnits { get; set; }
    public DateOnly? BestBefore { get; set; }
    public int RulePercent { get; set; }                // what the rules said, before the AI's view
    public int MaxDays { get; set; }                    // the longest it may run (for Expiring: ends before the best-before date)

    public string By { get; set; } = "rules";           // "ai" or "rules"
    public string? Model { get; set; }
    public string? Note { get; set; }                   // why the rules wrote it, when they did
    public int? AiInputTokens { get; set; }
    public int? AiOutputTokens { get; set; }
    public decimal? AiCostUsd { get; set; }

    public SuggestionStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewedBy { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime? StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public string? ShopifyDiscountId { get; set; }      // gid://shopify/DiscountCodeNode/... when created through the Admin API
    public bool Sample { get; set; }                    // made by the "Sample suggestions" button; never sent to Shopify
}
