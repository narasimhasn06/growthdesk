using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.WarRoom;

/// Day 36: one pause of one automation, from Pause to Resume. At most one is open for each automation (a unique index). The
/// automations themselves look at Workspace.Paused and Journey.PausedAt; this row says who, why and what the resume did.
public sealed class AutomationPause : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Key { get; set; } = "";           // PauseRules: "store", "texter", "journey:{id}"
    public string Name { get; set; } = "";          // as it was called when it was paused
    public DateTime PausedAt { get; set; }
    public string PausedBy { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime? ResumedAt { get; set; }
    public string? ResumedBy { get; set; }
    public string? Outcome { get; set; }            // what happened to what had waited
}

public enum IncidentStatus { Open, Closed }

/// Day 36: something that broke for good, or that a person wrote down. One open incident for each cause (Key); more failures of
/// the same cause are added to it. Only a person closes one, with the cause.
public sealed class Incident : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Key { get; set; } = "";           // IncidentRules: "store", "alerts", "pause:texter"; "" when a person opened it
    public string Title { get; set; } = "";
    public IncidentStatus Status { get; set; }
    public int Failures { get; set; }
    public DateTime OpenedAt { get; set; }
    public string OpenedBy { get; set; } = "";
    public DateTime LastAt { get; set; }            // the newest failure
    public DateTime? ClosedAt { get; set; }
    public string? ClosedBy { get; set; }
    public string? Cause { get; set; }
    public DateTime? AlertedAt { get; set; }        // the team was told, or there is nowhere to tell it
    public DateTime? AlertClaimedAt { get; set; }
    public int AlertTries { get; set; }
    public string? AlertNote { get; set; }
}

public sealed class IncidentNote : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid IncidentId { get; set; }
    public DateTime At { get; set; }
    public string By { get; set; } = "";
    public string Text { get; set; } = "";
}

/// Day 36: a failure that belongs to an incident. (Kind, RefId, At) is unique, so the watcher counts each one once, also after
/// the incident was closed; the same delivery that dies again later is a new failure.
public sealed class IncidentFailure : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid IncidentId { get; set; }
    public string Kind { get; set; } = "";          // FailureKinds
    public string RefId { get; set; } = "";
    public DateTime At { get; set; }
    public string What { get; set; } = "";
}
