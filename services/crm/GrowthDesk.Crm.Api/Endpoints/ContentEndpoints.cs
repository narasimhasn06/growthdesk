using System.Security.Claims;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ContentSlotRow(Guid? Id, int Day, int Hour, string Channel, string Format, string Language, string Theme);
public sealed record ContentPostRow(Guid Id, int Version, DateOnly Day, int Hour, string Channel, string Format, string Language, string Theme, string Status,
    string Topic, string Caption, string Hashtags, IReadOnlyList<ContentScene> Script, string By, string? Problem, string? Note, string? Model, string? CheckedBy,
    decimal? AiCostUsd, string PlannedBy, string? DecidedBy, DateTime? DecidedAt, int MaxCaption);
public sealed record ContentView(DateOnly Week, DateOnly Today, string TimeZone, bool AiOn, string Facts, IReadOnlyList<ContentSlotRow> Slots, IReadOnlyList<ContentPostRow> Posts);
public sealed record ContentPlanBody(DateOnly Week);
public sealed record ContentPlanned(int Added);
public sealed record ContentSettingsBody(string? Facts, IReadOnlyList<ContentSlotRow>? Slots);
public sealed record ContentEditBody(int Version, string? Topic, string? Caption, string? Hashtags, IReadOnlyList<ContentScene?>? Script);
public sealed record ContentActionBody(int Version, string? Wish);

/// Day 33: the content calendar. Members read; managers plan, edit and decide. Claude's connector may only read (WorkspaceFilter).
/// Nothing here posts to a channel.
public static class ContentEndpoints
{
    public static void MapContentEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/content", Get);
        w.MapPost("/content/plan", Plan);
        w.MapPut("/content/settings", Save);
        w.MapPut("/content/posts/{id:guid}", Edit);
        w.MapPost("/content/posts/{id:guid}/{action:regex(^(approve|posted|skip|reopen|rewrite)$)}", Act);
    }

    private static Task<Workspace> Ws(CrmDb db, WorkspaceAccess access, CancellationToken ct) => db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);

    private static async Task<string> Who(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        return !string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team";
    }

    private static ContentPostRow Row(ContentPost p) => new(p.Id, p.Version, p.Day, p.Hour, p.Channel.ToString(), p.Format.ToString(), p.Language, p.Theme, p.Status.ToString(),
        p.Topic, p.Caption, p.Hashtags, ContentRules.Read(p.Script), p.By, p.Problem, p.Note, p.Model, p.CheckedBy, p.AiCostUsd, p.PlannedBy, p.DecidedBy, p.DecidedAt,
        ContentRules.MaxCaption(p.Channel));

    private static ContentSlotRow Row(ContentSlot s) => new(s.Id, s.Day, s.Hour, s.Channel.ToString(), s.Format.ToString(), s.Language, s.Theme);

    private static async Task<IResult> Get(DateOnly? week, CrmDb db, WorkspaceAccess access, ContentWriter writer, TimeProvider clock, CancellationToken ct)
    {
        var ws = await Ws(db, access, ct);
        var today = BookingRules.Today(ws, clock.GetUtcNow().UtcDateTime);
        var this_ = ContentRules.Monday(today);
        var monday = ContentRules.Monday(week is { } asked && asked >= this_.AddDays(-7 * ContentRules.WeeksBack) && asked <= this_.AddDays(7 * ContentRules.WeeksAhead + 6) ? asked : today);
        var last = monday.AddDays(6);
        var posts = await db.ContentPosts.AsNoTracking().Where(p => p.Day >= monday && p.Day <= last).OrderBy(p => p.Day).ThenBy(p => p.Hour).ThenBy(p => p.Id).ToListAsync(ct);
        var slots = await db.ContentSlots.AsNoTracking().ToListAsync(ct);
        return Results.Ok(new ContentView(monday, today, ws.TimeZone, writer.Enabled, ws.ContentFacts,
            [.. slots.OrderBy(s => (s.Day + 6) % 7).ThenBy(s => s.Hour).Select(Row)], [.. posts.Select(Row)]));
    }

    private static async Task<IResult> Plan(ContentPlanBody req, CrmDb db, WorkspaceAccess access, ContentService content, ContentSignal signal, ClaimsPrincipal user,
        IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can plan the calendar.");
        try
        {
            var added = await content.PlanAsync(await Ws(db, access, ct), req.Week, await Who(db, access, user, ct), ct);
            if (added > 0)
            {
                await audit.WriteAsync("Plan", "Content", req.Week.ToString("yyyy-MM-dd"), $"{access.AuditTag} {added} posts");
                signal.Poke();
            }
            return Results.Ok(new ContentPlanned(added));
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    /// Facts and slots, each only when sent. A slot keeps its id, so a week that is planned already doesn't get it twice.
    private static async Task<IResult> Save(ContentSettingsBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the calendar's settings.");
        var ws = await Ws(db, access, ct);
        if (req.Facts is { } facts)
        {
            facts = facts.ReplaceLineEndings("\n").Trim();
            if (facts.Length > ContentRules.MaxFacts) return CrmResults.Invalid("facts", $"Keep the facts under {ContentRules.MaxFacts} characters.");
            ws.ContentFacts = facts;
        }
        if (req.Slots is { } rows)
        {
            if (rows.Count > ContentRules.MaxSlots) return CrmResults.Invalid("slots", $"Plan at most {ContentRules.MaxSlots} posts a week.");
            var old = await db.ContentSlots.ToDictionaryAsync(s => s.Id, ct);
            var kept = new HashSet<Guid>();
            foreach (var row in rows)
            {
                if (row is null || !Enum.TryParse<ContentChannel>(row.Channel, out var channel) || !Enum.TryParse<ContentFormat>(row.Format, out var format))
                    return CrmResults.Invalid("slots", "Choose a channel and a format.");
                var slot = row.Id is { } id && old.TryGetValue(id, out var known) && kept.Add(id) ? known : db.ContentSlots.Add(new ContentSlot()).Entity;
                (slot.Day, slot.Hour, slot.Channel, slot.Format, slot.Language, slot.Theme) = (row.Day, row.Hour, channel, format, row.Language ?? "", (row.Theme ?? "").Trim());
                if (ContentRules.SlotProblem(slot) is { } problem) return CrmResults.Invalid("slots", problem);
            }
            db.ContentSlots.RemoveRange(old.Values.Where(s => !kept.Contains(s.Id)));
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "ContentSettings", ws.Slug, $"{access.AuditTag} facts={ws.ContentFacts.Length} chars, slots={(req.Slots is null ? "same" : req.Slots.Count)}");
        return Results.NoContent();
    }

    private static async Task<IResult> Edit(Guid id, ContentEditBody req, WorkspaceAccess access, ContentService content, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change a post.");
        var script = (req.Script ?? []).OfType<ContentScene>().Select(s => new ContentScene(s.Seconds, (s.Shot ?? "").Trim(), (s.Say ?? "").Trim(), (s.OnScreen ?? "").Trim())).ToList();
        var text = new ContentText((req.Topic ?? "").Trim(), (req.Caption ?? "").ReplaceLineEndings("\n").Trim(), ContentRules.Tags([.. (req.Hashtags ?? "").Split(' ')]), script);
        return await Change(content.EditAsync(id, req.Version, text, ct), "Update", access, audit);
    }

    private static async Task<IResult> Act(Guid id, string action, ContentActionBody req, CrmDb db, WorkspaceAccess access, ContentService content, ContentSignal signal,
        ClaimsPrincipal user, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can decide about a post.");
        var by = await Who(db, access, user, ct);
        var result = await Change(action switch
        {
            "approve" => content.ApproveAsync(id, req.Version, by, ct),
            "posted" => content.PostedAsync(id, req.Version, by, ct),
            "skip" => content.SkipAsync(id, req.Version, by, ct),
            "reopen" => content.ReopenAsync(id, req.Version, by, ct),
            _ => content.RewriteAsync(id, req.Version, req.Wish, ct),
        }, char.ToUpperInvariant(action[0]) + action[1..], access, audit);
        if (action == "rewrite") signal.Poke();
        return result;
    }

    private static async Task<IResult> Change(Task<ContentPost> work, string what, WorkspaceAccess access, IAuditLog audit)
    {
        try
        {
            var p = await work;
            await audit.WriteAsync(what, "ContentPost", p.Id.ToString(), $"{access.AuditTag} {p.Channel} {p.Day:yyyy-MM-dd} {p.Status}");
            return Results.Ok(Row(p));
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static IResult Refuse(ContentRefused r) => Results.Problem(r.Message, statusCode: r.Status);
}
