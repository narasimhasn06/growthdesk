using System.Security.Claims;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ClipVideoRow(Guid Id, int Version, string Title, int Seconds, string Status, string? Note, string? Model, decimal? AiCostUsd, string AddedBy, DateTime CreatedAt,
    int Clips, int Approved, int Held);
public sealed record ClipVideosView(bool AiOn, IReadOnlyList<ClipVideoRow> Videos);
public sealed record ClipRow(Guid Id, int Version, int From, int To, double Seconds, string Status, string Title, string Hook, string Caption, string Hashtags, string Why, string By,
    string? Problem, string? Note, string? CheckedBy, string? DecidedBy, DateTime? DecidedAt);
public sealed record ClipVideoView(bool AiOn, ClipVideoRow Video, IReadOnlyList<ClipLine> Lines, IReadOnlyList<ClipRow> Clips);
public sealed record ClipVideoBody(string? Title, string? Subtitles);
public sealed record ClipPickBody(int Version, string? Wish);
public sealed record ClipBody(int Version, int From, int To, string? Title, string? Hook, string? Caption, string? Hashtags);
public sealed record ClipActionBody(int Version);

/// What scripts/clips/make_clips.py reads. Format changes when an older script couldn't read it any more. Times are seconds. All sentences
/// of the video are in it, because the clip maker finds the real pauses by lining up the whole video.
public sealed record CutSentence(double Start, double End, string Text);
public sealed record CutClip(string Name, int From, int To, string Title, string Hook, string Caption, string Hashtags);
public sealed record CutList(string Kind, int Format, string Video, int Seconds, IReadOnlyList<CutSentence> Sentences, IReadOnlyList<CutClip> Clips);

/// Day 34: short clips from a long video. Members read; managers add, edit and decide. The video itself never comes here.
public static class ClipEndpoints
{
    public static void MapClipEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/content/videos", List);
        w.MapPost("/content/videos", Add);
        w.MapGet("/content/videos/{id:guid}", Get);
        w.MapDelete("/content/videos/{id:guid}", Remove);
        w.MapPost("/content/videos/{id:guid}/pick", Pick);
        w.MapGet("/content/videos/{id:guid}/cutlist", Cuts);
        w.MapPost("/content/videos/{id:guid}/clips", AddClip);
        w.MapPut("/content/clips/{id:guid}", Edit);
        w.MapPost("/content/clips/{id:guid}/{action:regex(^(approve|posted|skip|reopen)$)}", Act);
    }

    private static async Task<string> Who(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        return !string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team";
    }

    private static ClipVideoRow Row(ClipVideo v, IReadOnlyCollection<(ContentStatus Status, bool Held)> clips) => new(v.Id, v.Version, v.Title, v.Seconds, v.Status.ToString(), v.Note, v.Model,
        v.AiCostUsd, v.AddedBy, v.CreatedAt, clips.Count(c => c.Status != ContentStatus.Skipped), clips.Count(c => c.Status is ContentStatus.Approved or ContentStatus.Posted),
        clips.Count(c => c.Held && c.Status == ContentStatus.Draft));

    private static ClipRow Row(Clip c, IReadOnlyList<ClipLine> lines) => new(c.Id, c.Version, c.FromLine, c.ToLine, Math.Round(ClipRules.Seconds(lines, c.FromLine, c.ToLine), 1), c.Status.ToString(),
        c.Title, c.Hook, c.Caption, c.Hashtags, c.Why, c.By, c.Problem, c.Note, c.CheckedBy, c.DecidedBy, c.DecidedAt);

    private static ClipText Text(ClipBody b) => new(b.From, b.To, (b.Title ?? "").Trim(), (b.Hook ?? "").Trim(), (b.Caption ?? "").ReplaceLineEndings("\n").Trim(), ContentRules.Tags([.. (b.Hashtags ?? "").Split(' ')]));

    private static async Task<IResult> List(CrmDb db, ClipPicker picker, CancellationToken ct)
    {
        // without the transcripts, which can be long
        var videos = await db.ClipVideos.AsNoTracking().OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id)
            .Select(v => new ClipVideo { Id = v.Id, Version = v.Version, Title = v.Title, Seconds = v.Seconds, Status = v.Status, Note = v.Note, Model = v.Model, AiCostUsd = v.AiCostUsd, AddedBy = v.AddedBy, CreatedAt = v.CreatedAt })
            .ToListAsync(ct);
        var clips = (await db.Clips.AsNoTracking().Select(c => new { c.VideoId, c.Status, Held = c.Problem != null }).ToListAsync(ct)).ToLookup(c => c.VideoId, c => (c.Status, c.Held));
        return Results.Ok(new ClipVideosView(picker.Enabled, [.. videos.Select(v => Row(v, [.. clips[v.Id]]))]));
    }

    private static async Task<IResult> Get(Guid id, CrmDb db, ClipPicker picker, CancellationToken ct)
    {
        if (await db.ClipVideos.AsNoTracking().SingleOrDefaultAsync(v => v.Id == id, ct) is not { } v) return Results.Problem("Video not found.", statusCode: 404);
        var lines = ClipRules.Read(v.Transcript);
        var clips = await db.Clips.AsNoTracking().Where(c => c.VideoId == id).OrderBy(c => c.FromLine).ThenBy(c => c.Id).ToListAsync(ct);
        return Results.Ok(new ClipVideoView(picker.Enabled, Row(v, [.. clips.Select(c => (c.Status, c.Problem != null))]), lines, [.. clips.Select(c => Row(c, lines))]));
    }

    private static async Task<IResult> Add(ClipVideoBody req, CrmDb db, WorkspaceAccess access, ClipService clips, ContentSignal signal, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can add a video.");
        try
        {
            var v = await clips.AddAsync((req.Title ?? "").Replace("\0", "").Trim(), req.Subtitles ?? "", await Who(db, access, user, ct), ct);
            await audit.WriteAsync("Create", "ClipVideo", v.Id.ToString(), $"{access.AuditTag} {v.Seconds} s");
            signal.Poke();
            return Results.Ok(Row(v, []));
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static async Task<IResult> Remove(Guid id, WorkspaceAccess access, ClipService clips, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can remove a video.");
        try
        {
            await clips.RemoveAsync(id, ct);
            await audit.WriteAsync("Delete", "ClipVideo", id.ToString(), access.AuditTag);
            return Results.NoContent();
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static async Task<IResult> Pick(Guid id, ClipPickBody req, WorkspaceAccess access, ClipService clips, ContentSignal signal, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can have clips chosen.");
        try
        {
            await clips.PickAgainAsync(id, req.Version, req.Wish, ct);
            await audit.WriteAsync("Pick", "ClipVideo", id.ToString(), access.AuditTag);
            signal.Poke();
            return Results.NoContent();
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    /// The approved clips, for the clip maker on someone's computer. Posted ones too: they may have to be made again.
    private static async Task<IResult> Cuts(Guid id, CrmDb db, CancellationToken ct)
    {
        if (await db.ClipVideos.AsNoTracking().SingleOrDefaultAsync(v => v.Id == id, ct) is not { } v) return Results.Problem("Video not found.", statusCode: 404);
        var lines = ClipRules.Read(v.Transcript);
        var clips = await db.Clips.AsNoTracking().Where(c => c.VideoId == id && (c.Status == ContentStatus.Approved || c.Status == ContentStatus.Posted)).OrderBy(c => c.FromLine).ThenBy(c => c.Id).ToListAsync(ct);
        if (clips.Count == 0) return Results.Problem("Approve at least one clip first.", statusCode: 409);
        return Results.Ok(new CutList("growthdesk-cutlist", 1, v.Title, v.Seconds, [.. lines.Select(l => new CutSentence(l.Start / 1000.0, l.End / 1000.0, l.Text))],
            [.. clips.Select((c, i) => new CutClip($"{i + 1:00}-{ClipRules.Slug(c.Title)}", c.FromLine, c.ToLine, c.Title, c.Hook, c.Caption, c.Hashtags))]));
    }

    private static async Task<IResult> AddClip(Guid id, ClipBody req, CrmDb db, WorkspaceAccess access, ClipService clips, IAuditLog audit, CancellationToken ct) =>
        !access.CanManage ? CrmResults.Forbidden("Only a workspace manager can add a clip.") : await Change(clips.AddClipAsync(id, Text(req), ct), "Create", db, access, audit, ct);

    private static async Task<IResult> Edit(Guid id, ClipBody req, CrmDb db, WorkspaceAccess access, ClipService clips, IAuditLog audit, CancellationToken ct) =>
        !access.CanManage ? CrmResults.Forbidden("Only a workspace manager can change a clip.") : await Change(clips.EditAsync(id, req.Version, Text(req), ct), "Update", db, access, audit, ct);

    private static async Task<IResult> Act(Guid id, string action, ClipActionBody req, CrmDb db, WorkspaceAccess access, ClipService clips, ClaimsPrincipal user, IAuditLog audit, CancellationToken ct) =>
        !access.CanManage ? CrmResults.Forbidden("Only a workspace manager can decide about a clip.")
            : await Change(clips.ActAsync(id, req.Version, action, await Who(db, access, user, ct), ct), char.ToUpperInvariant(action[0]) + action[1..], db, access, audit, ct);

    private static async Task<IResult> Change(Task<Clip> work, string what, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        try
        {
            var c = await work;
            await audit.WriteAsync(what, "Clip", c.Id.ToString(), $"{access.AuditTag} {c.FromLine}-{c.ToLine} {c.Status}");
            var transcript = await db.ClipVideos.AsNoTracking().Where(v => v.Id == c.VideoId).Select(v => v.Transcript).SingleAsync(ct);
            return Results.Ok(Row(c, ClipRules.Read(transcript)));
        }
        catch (ContentRefused r) { return Refuse(r); }
    }

    private static IResult Refuse(ContentRefused r) => Results.Problem(r.Message, statusCode: r.Status);
}
