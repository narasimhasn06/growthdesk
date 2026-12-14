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

/// How a new lead from intake gets its owner. Manual leaves it unassigned for a manager to pick up.
public enum RoutingMode { Manual, RoundRobin }

public sealed class Workspace
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Slug { get; set; } = "";          // URL key: harbourline, northpaw, falcon
    public string Name { get; set; } = "";
    public string Industry { get; set; } = "";
    public string TimeZone { get; set; } = "UTC";   // IANA id; texting hours (Day 5) use the contact's own zone
    public string Currency { get; set; } = "GBP";
    public string DefaultCountry { get; set; } = "";   // ISO 3166 code; phones typed without +country use it (Day 4)
    public RoutingMode RoutingMode { get; set; } = RoutingMode.Manual;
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
    public DateTime? LastLeadAssignedAt { get; set; }   // round-robin turn: the seat waiting longest goes next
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
    public string? Phone { get; set; }              // E.164 (+447700900101) since Day 4; see PhoneNumbers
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
    public string? Notes { get; set; }              // the enquiry text from a form, quiz answers, an import's notes
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime StageChangedAt { get; set; }
}

/// Where outside leads come from. Each source has its own secret key; the webhook finds the source by the
/// key's SHA-256 hash, so the key itself is shown once and never stored.
public enum IntakeKind { WebForm, Quiz, Zillow, MetaLeadAd, Api }

public sealed class IntakeSource : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public IntakeKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";       // hex SHA-256 of the key
    public string KeyPrefix { get; set; } = "";     // first characters, so people can tell keys apart
    public Guid? PipelineId { get; set; }           // null: the workspace's default pipeline
    public List<string> Tags { get; set; } = [];    // added to every contact from this source
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastReceivedAt { get; set; }
    public int ReceivedCount { get; set; }
}

/// What happened to one incoming lead. Created: new contact and lead. Merged: matched an existing contact.
/// Duplicate: the same external id was seen before (a webhook retry). Rejected: spam, or no way to reach them.
public enum IntakeOutcome { Created, Merged, Duplicate, Rejected }

/// One row per lead received by webhook, sample or CSV import. Holds ids and a short summary,
/// never the raw payload, so the log carries no more personal data than the contact itself.
public sealed class IntakeEvent : IWorkspaceOwned
{
    public long Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? SourceId { get; set; }             // null for CSV import
    public string Channel { get; set; } = "";       // form, quiz, zillow, meta, api, csv
    public string? ExternalId { get; set; }         // the sender's own id; a repeat is a Duplicate
    public DateTime ReceivedAt { get; set; }
    public IntakeOutcome Outcome { get; set; }
    public string? Reason { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? AssignedMemberId { get; set; }
    public string Summary { get; set; } = "";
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
