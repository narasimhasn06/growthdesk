using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.ClientPacks;

/// Day 37: one client of the consultant, from the first call to the handover. The comparison and the costs are worked out each time it is read.
public sealed class ClientPack : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public int Version { get; set; } = 1;
    public string Client { get; set; } = "";
    public string Answers { get; set; } = "{}";     // JSON: question key → answer (PackQuestions)
    public decimal? Hours { get; set; }             // the consultant's own estimate of the work, once
    public decimal? HourUsd { get; set; }
    public string Stack { get; set; } = "";         // CostRules.Stacks; "" until somebody chooses
    public string? StackWhy { get; set; }
    public string? StackBy { get; set; }
    public DateTime? StackAt { get; set; }
    public bool Sample { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// Day 37: one ticked item of the handover checklist. Unticking removes the row; the audit log keeps who did it.
public sealed class ClientPackTick : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid PackId { get; set; }
    public string Item { get; set; } = "";          // HandoverRules
    public bool NotNeeded { get; set; }             // false: done
    public string Note { get; set; } = "";
    public DateTime At { get; set; }
    public string By { get; set; } = "";
}
