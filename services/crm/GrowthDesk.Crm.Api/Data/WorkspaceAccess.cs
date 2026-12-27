namespace GrowthDesk.Crm.Api.Data;

/// The workspace this request works in and what the signed-in user may do there.
/// Scoped per request; WorkspaceFilter fills it from the {ws} route value, CrmSeeder fills it per workspace.
/// Until it is set, every workspace-owned query returns nothing and every save of one fails.
public sealed class WorkspaceAccess
{
    public Guid WorkspaceId { get; private set; }
    public string Slug { get; private set; } = "";
    public string Currency { get; private set; } = "GBP";
    public string DefaultCountry { get; private set; } = "";
    public Guid? MemberId { get; private set; }
    public MemberRole Role { get; private set; } = MemberRole.Viewer;

    public bool IsSet => WorkspaceId != Guid.Empty;
    public bool CanEdit => Role is MemberRole.Manager or MemberRole.Seat;
    public bool CanManage => Role == MemberRole.Manager;

    /// Set only for a seat: the member whose leads and contacts it may see.
    public Guid? SeatMemberId => Role == MemberRole.Seat ? MemberId : null;

    /// Day 30: "Claude" when the call comes through the MCP server. It stands in the audit log.
    public string? Via { get; private set; }
    public void SetVia(string client) => Via = client;

    public void Set(Workspace ws, Guid? memberId, MemberRole role)
    {
        WorkspaceId = ws.Id;
        Slug = ws.Slug;
        Currency = ws.Currency;
        DefaultCountry = ws.DefaultCountry;
        MemberId = memberId;
        Role = role;
    }

    /// Prefix for audit details, so the workspace audit feed can find its own entries.
    public string AuditTag => Via is null ? $"ws={Slug};" : $"ws={Slug}; via={Via};";
}
