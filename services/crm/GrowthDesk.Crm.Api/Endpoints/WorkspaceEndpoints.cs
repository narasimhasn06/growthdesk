using System.Net.Mail;
using System.Security.Claims;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using GrowthDesk.Shared.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record WorkspaceCard(string Slug, string Name, string Industry, string TimeZone, string Currency,
    string MyRole, int Contacts, int OpenLeads);
public sealed record WorkspaceInfo(string Slug, string Name, string Industry, string TimeZone, string Currency,
    string MyRole, Guid? MemberId, bool CanEdit, bool CanManage, string DefaultCountry, string RoutingMode,
    int TextingStartHour, int TextingEndHour);
/// Day 5: texting hours are optional, so a Day 4 client that sends only country and routing keeps them as they are.
public sealed record WorkspaceSettings(string? DefaultCountry, string? RoutingMode, int? TextingStartHour = null, int? TextingEndHour = null);
public sealed record MemberDto(Guid Id, string Email, string DisplayName, string Role, bool Active, bool SignedIn);
public sealed record NewMember(string? Email, string? DisplayName, string? Role);
public sealed record MemberUpdate(string? Role, bool Active);
public sealed record AuditRow(long Id, DateTime At, string? UserEmail, string Action, string Entity, string EntityId, string? Details);

public static class WorkspaceEndpoints
{
    public static RouteGroupBuilder MapWorkspaceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/crm/workspaces", ListMine).RequireAuthorization(Policies.Read);

        // Everything inside a workspace hangs off this group; WorkspaceFilter sets the tenant first.
        var w = app.MapGroup("/api/crm/w/{ws}").RequireAuthorization(Policies.Read).AddEndpointFilter<WorkspaceFilter>();
        w.MapGet("", Info);
        w.MapPut("/settings", UpdateSettings);
        w.MapGet("/members", ListMembers);
        w.MapPost("/members", AddMember);
        w.MapPut("/members/{id:guid}", UpdateMember);
        w.MapGet("/audit", Audit);
        return w;
    }

    private static async Task<IResult> ListMine(CrmDb db, ClaimsPrincipal user, CancellationToken ct)
    {
        var isAdmin = user.IsInRole(Roles.Admin);
        var isViewer = !isAdmin && !user.IsInRole(Roles.Agent);
        var cards = new List<WorkspaceCard>();
        foreach (var ws in await db.Workspaces.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct))
        {
            var member = await WorkspaceFilter.FindMemberAsync(db, ws.Id, user, ct);
            if (member is null && !isAdmin) continue;
            if (user.FindFirstValue(ConnectorClaims.Workspace) is { } only && only != ws.Slug) continue;   // Day 30
            var role = isAdmin ? MemberRole.Manager : isViewer ? MemberRole.Viewer : member!.Role;
            Guid? seat = role == MemberRole.Seat ? member!.Id : null;

            var leads = db.Leads.IgnoreQueryFilters().Where(l => l.WorkspaceId == ws.Id && l.Stage!.Kind == StageKind.Open);
            var contacts = db.Contacts.IgnoreQueryFilters().Where(c => c.WorkspaceId == ws.Id);
            if (seat is not null)
            {
                leads = leads.Where(l => l.AssignedMemberId == seat);
                contacts = contacts.Where(c => c.OwnerMemberId == seat || c.Leads.Any(l => l.AssignedMemberId == seat));
            }
            cards.Add(new WorkspaceCard(ws.Slug, ws.Name, ws.Industry, ws.TimeZone, ws.Currency, role.ToString(),
                await contacts.CountAsync(ct), await leads.CountAsync(ct)));
        }
        return Results.Ok(cards);
    }

    private static async Task<IResult> Info(CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        return Results.Ok(ToInfo(ws, access));
    }

    private static WorkspaceInfo ToInfo(Workspace ws, WorkspaceAccess access) =>
        new(ws.Slug, ws.Name, ws.Industry, ws.TimeZone, ws.Currency, access.Role.ToString(), access.MemberId,
            access.CanEdit, access.CanManage, ws.DefaultCountry, ws.RoutingMode.ToString(),
            ws.TextingStartHour, ws.TextingEndHour);

    /// Day 4: the country phones are read in, and how intake assigns new leads. Day 5: texting hours.
    private static async Task<IResult> UpdateSettings(WorkspaceSettings req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change workspace settings.");
        var country = req.DefaultCountry?.Trim().ToUpperInvariant() ?? "";
        if (!PhoneNumbers.IsSupportedCountry(country))
            return CrmResults.Invalid("defaultCountry", $"Choose one of {string.Join(", ", PhoneNumbers.SupportedCountries)}.");
        if (!Enum.TryParse<RoutingMode>(req.RoutingMode, true, out var routing) || !Enum.IsDefined(routing))
            return CrmResults.Invalid("routingMode", "Choose Manual or RoundRobin.");

        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var start = req.TextingStartHour ?? ws.TextingStartHour;
        var end = req.TextingEndHour ?? ws.TextingEndHour;
        if (start is < 0 or > 23 || end is < 1 or > 24 || end - start < 4)
            return CrmResults.Invalid("textingStartHour", "Texting hours need a start from 0 to 23 and an end at least 4 hours later, up to 24.");
        var before = $"{ws.DefaultCountry}/{ws.RoutingMode}/{ws.TextingStartHour}-{ws.TextingEndHour}";
        ws.DefaultCountry = country;
        ws.RoutingMode = routing;
        ws.TextingStartHour = start;
        ws.TextingEndHour = end;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Workspace", ws.Id.ToString(),
            $"{access.AuditTag} settings {before} -> {country}/{routing}/{start}-{end}");
        return Results.Ok(ToInfo(ws, access));
    }

    private static async Task<IResult> ListMembers(CrmDb db, CancellationToken ct) =>
        Results.Ok(await db.Members.AsNoTracking().OrderBy(m => m.DisplayName)
            .Select(m => new MemberDto(m.Id, m.Email, m.DisplayName, m.Role.ToString(), m.Active, m.UserId != null))
            .ToListAsync(ct));

    private static async Task<IResult> AddMember(NewMember req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can add members.");
        var email = req.Email?.Trim().ToLowerInvariant() ?? "";
        if (!IsEmail(email)) return CrmResults.Invalid("email", "Enter a valid email address.");
        var name = req.DisplayName?.Trim() ?? "";
        if (name.Length is < 1 or > 120) return CrmResults.Invalid("displayName", "Enter a name of up to 120 characters.");
        if (!Enum.TryParse<MemberRole>(req.Role, true, out var role)) return CrmResults.Invalid("role", "Choose Manager, Seat or Viewer.");
        if (await db.Members.AnyAsync(m => m.Email == email, ct)) return CrmResults.Conflict("That person is already a member.");

        var m = new WorkspaceMember { Email = email, DisplayName = name, Role = role, AddedAt = clock.GetUtcNow().UtcDateTime };
        db.Members.Add(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Member", m.Id.ToString(), $"{access.AuditTag} {email} as {role}");
        return Results.Created($"/api/crm/w/{access.Slug}/members/{m.Id}",
            new MemberDto(m.Id, m.Email, m.DisplayName, m.Role.ToString(), m.Active, false));
    }

    private static async Task<IResult> UpdateMember(Guid id, MemberUpdate req, CrmDb db, WorkspaceAccess access,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change members.");
        if (!Enum.TryParse<MemberRole>(req.Role, true, out var role)) return CrmResults.Invalid("role", "Choose Manager, Seat or Viewer.");
        var m = await db.Members.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return CrmResults.NotFound("Member");

        var losesManager = m.Role == MemberRole.Manager && m.Active && (role != MemberRole.Manager || !req.Active);
        if (losesManager && !await db.Members.AnyAsync(x => x.Id != id && x.Active && x.Role == MemberRole.Manager, ct))
            return CrmResults.Conflict("A workspace needs at least one active manager.");

        var before = $"{m.Role}/{(m.Active ? "active" : "inactive")}";
        m.Role = role;
        m.Active = req.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Member", m.Id.ToString(),
            $"{access.AuditTag} {m.Email}: {before} -> {m.Role}/{(m.Active ? "active" : "inactive")}");
        return Results.Ok(new MemberDto(m.Id, m.Email, m.DisplayName, m.Role.ToString(), m.Active, m.UserId != null));
    }

    private static async Task<IResult> Audit(CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can read the audit log.");
        var tag = access.AuditTag;
        return Results.Ok(await db.Set<AuditEntry>().AsNoTracking()
            .Where(a => a.Details != null && a.Details.StartsWith(tag))
            .OrderByDescending(a => a.Id).Take(100)
            .Select(a => new AuditRow(a.Id, a.At, a.UserEmail, a.Action, a.Entity, a.EntityId, a.Details))
            .ToListAsync(ct));
    }

    internal static bool IsEmail(string email) =>
        email.Length <= 256 && MailAddress.TryCreate(email, out var a) && a.Address == email && email.Contains('.');
}
