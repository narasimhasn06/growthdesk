namespace GrowthDesk.Crm.Api.Data;

/// Every row that belongs to one workspace (tenant). CrmDb filters these by the current workspace
/// and refuses to save one that belongs to another workspace.
public interface IWorkspaceOwned
{
    Guid WorkspaceId { get; set; }
}

/// A member's role inside one workspace. Platform admins act as Manager everywhere;
/// a signed-in Viewer (global role) is always capped at Viewer.
public enum MemberRole { Manager, Seat, Viewer }

/// Where a stage sits in the funnel. Won and Lost close the lead.
public enum StageKind { Open, Won, Lost }

public sealed class Workspace
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Slug { get; set; } = "";          // URL key: harbourline, northpaw, falcon
    public string Name { get; set; } = "";
    public string Industry { get; set; } = "";
    public string TimeZone { get; set; } = "UTC";   // IANA id; texting hours (Day 5) use the contact's own zone
    public string Currency { get; set; } = "GBP";
    public DateTime CreatedAt { get; set; }
}

public sealed class WorkspaceMember : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Email { get; set; } = "";         // lower case; how a member is added before first sign-in
    public string? UserId { get; set; }             // the gateway user id ("sub"), bound on first sign-in
    public string DisplayName { get; set; } = "";
    public MemberRole Role { get; set; }
    public bool Active { get; set; } = true;
    public DateTime AddedAt { get; set; }
}

public sealed class Pipeline : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public int Position { get; set; }
    public bool IsDefault { get; set; }
    public List<Stage> Stages { get; set; } = [];
}

public sealed class Stage : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid PipelineId { get; set; }
    public string Name { get; set; } = "";
    public int Position { get; set; }
    public StageKind Kind { get; set; }
}

public sealed class Contact : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }              // stored as typed today; Day 4 normalises to E.164
    public string? Company { get; set; }
    public string Source { get; set; } = "Manual";
    public List<string> Tags { get; set; } = [];
    public Guid? OwnerMemberId { get; set; }        // a seat sees contacts it owns or has a lead for
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<Lead> Leads { get; set; } = [];
}

public sealed class Lead : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid ContactId { get; set; }
    public Contact? Contact { get; set; }
    public Guid PipelineId { get; set; }
    public Guid StageId { get; set; }
    public Stage? Stage { get; set; }
    public string Title { get; set; } = "";
    public decimal? Value { get; set; }
    public Guid? AssignedMemberId { get; set; }
    public WorkspaceMember? AssignedMember { get; set; }
    public string Source { get; set; } = "Manual";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime StageChangedAt { get; set; }
}

/// One row per stage move, for the lead timeline and (Day 9) time-in-stage reporting.
public sealed class LeadStageChange : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid LeadId { get; set; }
    public Guid? FromStageId { get; set; }
    public Guid ToStageId { get; set; }
    public DateTime At { get; set; }
    public string By { get; set; } = "";
}
