using System.Security.Claims;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Research;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// State: "New", "Still there" or "Aside"; empty on the first check, when there is nothing to compare.
public sealed record FindingRow(string Key, string Weight, string Page, string Title, string Evidence, string Fix, string State);
public sealed record SeoSiteRow(Guid Id, string Address, string Status, bool Demo, string AddedBy, DateTime CreatedAt, DateTime? CheckedAt, string? Problem, int High, int Medium, int Low);
public sealed record SeoAuditView(DateTime At, DateTime? Before, string? Problem, string? Note, string? Model, decimal? AiCostUsd, IReadOnlyList<SeoPageRow> Pages,
    IReadOnlyList<FindingRow> Findings, IReadOnlyList<Finding> Fixed, IReadOnlyList<PageWords> Words);
public sealed record SeoSitesView(bool AiOn, IReadOnlyList<SeoSiteRow> Sites);
public sealed record SeoSiteView(SeoSiteRow Site, SeoAuditView? Audit);
public sealed record SeoSiteBody(string? Address);
public sealed record SeoAsideBody(string? Key, bool Aside);

public sealed record RivalRow(Guid Id, string Name, IReadOnlyList<string> Pages, bool Demo, string AddedBy);
public sealed record RivalReportView(DateOnly Week, string Status, string By, DateTime? At, string? Note, string? Model, string? CheckedBy, decimal? AiCostUsd,
    IReadOnlyList<RivalPoint> Points, IReadOnlyList<RivalPage> Changes);
public sealed record RivalsView(bool AiOn, bool Weekly, string TimeZone, DateOnly ThisWeek, IReadOnlyList<RivalRow> Rivals, IReadOnlyList<DateOnly> Weeks, RivalReportView? Report);
public sealed record RivalBody(string? Name, IReadOnlyList<string?>? Pages);
public sealed record RivalsWeeklyBody(bool On);

/// Day 35: website checks and the competitor watch. Members read; managers add, start and set aside. Claude's connector may only read.
public static class ResearchEndpoints
{
    public static void MapResearchEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/research/sites", Sites);
        w.MapPost("/research/sites", AddSite);
        w.MapGet("/research/sites/{id:guid}", Site);
        w.MapDelete("/research/sites/{id:guid}", RemoveSite);
        w.MapPost("/research/sites/{id:guid}/check", CheckSite);
        w.MapPost("/research/sites/{id:guid}/aside", SetAside);
        w.MapGet("/research/rivals", Rivals);
        w.MapPost("/research/rivals", AddRival);
        w.MapPut("/research/rivals/{id:guid}", EditRival);
        w.MapDelete("/research/rivals/{id:guid}", RemoveRival);
        w.MapPost("/research/rivals/read", ReadRivals);
        w.MapPut("/research/rivals/weekly", SetWeekly);
    }

    private static async Task<string> Who(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        return !string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team";
    }

    private static bool Demo(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && DemoSites.Has(u.Host);

    // ---- websites ----

    private static SeoSiteRow Row(SeoSite s, SeoAudit? last)
    {
        var aside = RivalRules.Read<string>(s.Aside).ToHashSet();
        var open = last is null ? [] : RivalRules.Read<Finding>(last.Findings).Where(f => !aside.Contains(f.Key)).ToList();
        return new(s.Id, s.Address, s.Status.ToString(), Demo(s.Address), s.AddedBy, s.CreatedAt, last?.At, last?.Problem,
            open.Count(f => f.Weight == Weight.High), open.Count(f => f.Weight == Weight.Medium), open.Count(f => f.Weight == Weight.Low));
    }

    private static async Task<IResult> Sites(CrmDb db, ResearchWriter writer, CancellationToken ct)
    {
        var sites = await db.SeoSites.AsNoTracking().OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).ToListAsync(ct);
        List<SeoSiteRow> rows = [];
        foreach (var s in sites) rows.Add(Row(s, await db.SeoAudits.AsNoTracking().Where(a => a.SiteId == s.Id).OrderByDescending(a => a.At).FirstOrDefaultAsync(ct)));   // five at most
        return Results.Ok(new SeoSitesView(writer.Enabled, rows));
    }

    private static async Task<IResult> Site(Guid id, CrmDb db, CancellationToken ct)
    {
        if (await db.SeoSites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) is not { } s) return CrmResults.NotFound("Website");
        var audits = await db.SeoAudits.AsNoTracking().Where(a => a.SiteId == id).OrderByDescending(a => a.At).ToListAsync(ct);
        if (audits.Count == 0) return Results.Ok(new SeoSiteView(Row(s, null), null));
        var now = audits[0];
        var before = now.Problem is null ? audits.Skip(1).FirstOrDefault(a => a.Problem is null) : null;   // a check that read nothing is no measure
        var (findings, pages, aside) = (RivalRules.Read<Finding>(now.Findings), RivalRules.Read<SeoPageRow>(now.Pages), RivalRules.Read<string>(s.Aside).ToHashSet());
        var old = before is null ? [] : RivalRules.Read<Finding>(before.Findings);
        var keys = old.Select(f => f.Key).ToHashSet();
        return Results.Ok(new SeoSiteView(Row(s, now), new(now.At, before?.At, now.Problem, now.Note, now.Model, now.AiCostUsd, pages,
            [.. findings.Select(f => new FindingRow(f.Key, f.Weight.ToString(), f.Page, f.Title, f.Evidence, f.Fix, aside.Contains(f.Key) ? "Aside" : before is null ? "" : keys.Contains(f.Key) ? "Still there" : "New"))],
            before is null ? [] : SeoRules.Fixed(old, findings, [.. pages.Where(p => p.Status != 0).Select(p => p.Path)]), RivalRules.Read<PageWords>(now.Words))));
    }

    private static async Task<IResult> AddSite(SeoSiteBody req, CrmDb db, WorkspaceAccess access, SeoService seo, ResearchSignal signal, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can add a website.");
        try
        {
            var s = await seo.AddAsync(req.Address, await Who(db, access, user, ct), ct);
            await audit.WriteAsync("Create", "SeoSite", s.Id.ToString(), $"{access.AuditTag} {ContentRules.Cut(s.Address, 200)}");
            signal.Poke();
            return Results.Ok(Row(s, null));
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static Task<IResult> RemoveSite(Guid id, WorkspaceAccess access, SeoService seo, IAuditLog audit, CancellationToken ct) =>
        Do(access, "remove a website", () => seo.RemoveAsync(id, ct), audit, "Delete", "SeoSite", id.ToString());

    private static Task<IResult> CheckSite(Guid id, WorkspaceAccess access, SeoService seo, ResearchSignal signal, IAuditLog audit, CancellationToken ct) =>
        Do(access, "check a website", () => seo.CheckAgainAsync(id, ct), audit, "Check", "SeoSite", id.ToString(), signal);

    private static Task<IResult> SetAside(Guid id, SeoAsideBody req, WorkspaceAccess access, SeoService seo, IAuditLog audit, CancellationToken ct) =>
        Do(access, "set a finding aside", () => seo.SetAsideAsync(id, req.Key, req.Aside, ct), audit, req.Aside ? "SetAside" : "TakeBack", "SeoFinding", id.ToString());

    // ---- competitors ----

    private static async Task<IResult> Rivals(DateOnly? week, CrmDb db, WorkspaceAccess access, ResearchWriter writer, TimeProvider clock, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var rivals = await db.Rivals.AsNoTracking().OrderBy(r => r.Name).ThenBy(r => r.Id).ToListAsync(ct);
        var weeks = await db.RivalReports.AsNoTracking().OrderByDescending(r => r.Week).Select(r => r.Week).ToListAsync(ct);
        var shown = week is { } w && weeks.Contains(w) ? w : weeks.FirstOrDefault();
        var r = weeks.Count == 0 ? null : await db.RivalReports.AsNoTracking().SingleOrDefaultAsync(x => x.Week == shown, ct);
        return Results.Ok(new RivalsView(writer.Enabled, ws.RivalsWeekly, ws.TimeZone, RivalService.Week(ws, clock.GetUtcNow().UtcDateTime), [.. rivals.Select(Row)], weeks,
            r is null ? null : new(r.Week, r.Status.ToString(), r.By, r.At, r.Note, r.Model, r.CheckedBy, r.AiCostUsd, RivalRules.Read<RivalPoint>(r.Points), RivalRules.Read<RivalPage>(r.Changes))));
    }

    private static RivalRow Row(Rival r)
    {
        var pages = RivalRules.Read<string>(r.Pages);
        return new(r.Id, r.Name, pages, pages.All(Demo), r.AddedBy);
    }

    private static Task<IResult> AddRival(RivalBody req, CrmDb db, WorkspaceAccess access, RivalService rivals, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct) =>
        SaveRival(null, req, db, access, rivals, user, audit, ct);

    private static Task<IResult> EditRival(Guid id, RivalBody req, CrmDb db, WorkspaceAccess access, RivalService rivals, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct) =>
        SaveRival(id, req, db, access, rivals, user, audit, ct);

    private static async Task<IResult> SaveRival(Guid? id, RivalBody req, CrmDb db, WorkspaceAccess access, RivalService rivals, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the competitors.");
        try
        {
            var r = await rivals.SaveAsync(id, req.Name, req.Pages, await Who(db, access, user, ct), ct);
            await audit.WriteAsync(id is null ? "Create" : "Update", "Rival", r.Id.ToString(), $"{access.AuditTag} {r.Name}");
            return Results.Ok(Row(r));
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static Task<IResult> RemoveRival(Guid id, WorkspaceAccess access, RivalService rivals, IAuditLog audit, CancellationToken ct) =>
        Do(access, "remove a competitor", () => rivals.RemoveAsync(id, ct), audit, "Delete", "Rival", id.ToString());

    private static Task<IResult> ReadRivals(CrmDb db, WorkspaceAccess access, RivalService rivals, ResearchSignal signal, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct) =>
        Do(access, "have the competitors read", async () => await rivals.ReadNowAsync(await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct), await Who(db, access, user, ct), ct),
            audit, "Read", "Rivals", access.WorkspaceId.ToString(), signal);

    private static Task<IResult> SetWeekly(RivalsWeeklyBody req, CrmDb db, WorkspaceAccess access, ResearchSignal signal, IAuditLog audit, CancellationToken ct) =>
        Do(access, "change the weekly reading", () => db.Workspaces.Where(x => x.Id == access.WorkspaceId).ExecuteUpdateAsync(u => u.SetProperty(x => x.RivalsWeekly, req.On), ct),
            audit, req.On ? "WeeklyOn" : "WeeklyOff", "Rivals", access.WorkspaceId.ToString(), signal);

    // ---- both ----

    private static async Task<IResult> Do(WorkspaceAccess access, string what, Func<Task> work, IAuditLog audit, string action, string entity, string id, ResearchSignal? signal = null)
    {
        if (!access.CanManage) return CrmResults.Forbidden($"Only a workspace manager can {what}.");
        try
        {
            await work();
            await audit.WriteAsync(action, entity, id, access.AuditTag);
            signal?.Poke();
            return Results.NoContent();
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static IResult Refuse(ContentRefused r) => Results.Problem(r.Message, statusCode: r.Status);
}
