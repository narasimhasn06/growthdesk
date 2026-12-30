using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Content;

/// Day 34: keeps the videos and their clips, and the rules for who may change what when. The caller sets the workspace.
public sealed class ClipService(CrmDb db, ClipPicker picker, TimeProvider clock, ILogger<ClipService> log)
{
    public const int MaxVideos = 50;
    private const string Stale = "This has changed since you opened it. Look at it again.";
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<ClipVideo> AddAsync(string title, string subtitles, string by, CancellationToken ct)
    {
        if (title.Length is 0 or > ClipRules.MaxVideoTitle) throw new ContentRefused(400, $"Give the video a name of at most {ClipRules.MaxVideoTitle} characters.");
        var (lines, problem) = ClipRules.Parse(subtitles);
        if (problem is not null) throw new ContentRefused(400, problem);
        if (await db.ClipVideos.CountAsync(ct) >= MaxVideos) throw new ContentRefused(409, $"A workspace keeps at most {MaxVideos} videos. Remove one first.");
        var v = new ClipVideo
        {
            Title = title, Transcript = ClipRules.Save(lines), Seconds = (int)Math.Ceiling(lines[^1].End / 1000.0),
            Status = ClipVideoStatus.Waiting, CreatedAt = Now, AddedBy = ContentRules.Cut(by, 80),
        };
        db.ClipVideos.Add(v);
        await db.SaveChangesAsync(ct);
        return v;
    }

    /// Chooses clips for the waiting videos of this workspace, one after another. A claim that is five minutes old was cut off and is taken again.
    public async Task<int> WorkAsync(Workspace ws, CancellationToken ct)
    {
        var done = 0;
        while (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var stale = Now - ContentRules.Lease;
            var next = await db.ClipVideos.AsNoTracking().Where(v => v.Status == ClipVideoStatus.Waiting && (v.ClaimedAt == null || v.ClaimedAt <= stale))
                .OrderBy(v => v.CreatedAt).ThenBy(v => v.Id).FirstOrDefaultAsync(ct);
            if (next is null) return done;
            var claimed = await db.ClipVideos.Where(v => v.Id == next.Id && v.Version == next.Version && v.Status == ClipVideoStatus.Waiting && (v.ClaimedAt == null || v.ClaimedAt <= stale))
                .ExecuteUpdateAsync(u => u.SetProperty(v => v.ClaimedAt, Now).SetProperty(v => v.Attempts, v => v.Attempts + 1), ct);
            if (claimed == 0) continue;   // another copy of the service was faster
            ClipPicks picks;
            if (next.Attempts >= ContentRules.MaxAttempts) picks = new([], "Choosing was cut off three times. Have it choose again, or add clips yourself.", null, null);
            else
            {
                var taken = (await db.Clips.AsNoTracking().Where(c => c.VideoId == next.Id).ToListAsync(ct)).Where(c => !Replaceable(c)).Select(c => (c.FromLine, c.ToLine)).ToList();
                picks = await picker.PickAsync(new(ws.Name, ws.Industry, next.Title, ClipRules.Read(next.Transcript), taken, next.Wish), ct);
            }
            if (await FinishAsync(next, picks)) done++;
        }
        return done;
    }

    /// "Choose again" replaces the AI's own drafts. What a person edited, wrote or decided about stays.
    private static bool Replaceable(Clip c) => c.Status == ContentStatus.Draft && c.By == "ai";

    /// Not cancelled at shutdown: the AI has been paid.
    private async Task<bool> FinishAsync(ClipVideo seen, ClipPicks picks)
    {
        var v = await db.ClipVideos.SingleOrDefaultAsync(x => x.Id == seen.Id && x.Version == seen.Version && x.Status == ClipVideoStatus.Waiting, CancellationToken.None);
        if (v is null) return false;
        var clips = await db.Clips.Where(c => c.VideoId == v.Id).ToListAsync(CancellationToken.None);
        if (picks.Picks.Count > 0)   // else the drafts from before stay
        {
            db.Clips.RemoveRange(clips.Where(Replaceable));
            // someone may have added or approved one while the AI was reading
            var taken = clips.Where(c => !Replaceable(c)).ToList();
            foreach (var p in picks.Picks.Where(p => !taken.Any(c => ClipRules.Overlap(p.Text.From, p.Text.To, c.FromLine, c.ToLine))))
                db.Clips.Add(new Clip
                {
                    VideoId = v.Id, FromLine = p.Text.From, ToLine = p.Text.To, Title = p.Text.Title, Hook = p.Text.Hook, Caption = p.Text.Caption, Hashtags = p.Text.Hashtags,
                    Why = p.Why, By = "ai", Problem = p.Problem, Note = p.Note, CheckedBy = p.CheckedBy, CreatedAt = Now, UpdatedAt = Now,
                });
            v.Model = picks.Model;
        }
        if (picks.CostUsd is { } cost) v.AiCostUsd = (v.AiCostUsd ?? 0) + cost;
        (v.Status, v.Note, v.Wish, v.ClaimedAt, v.Attempts, v.Version) = (ClipVideoStatus.Ready, picks.Note, null, null, 0, v.Version + 1);
        try { await db.SaveChangesAsync(CancellationToken.None); }
        catch (DbUpdateConcurrencyException)   // the video was removed, or a draft was changed: nothing of this answer is used
        {
            db.ChangeTracker.Clear();
            await db.ClipVideos.Where(x => x.Id == seen.Id && x.Version == seen.Version && x.Status == ClipVideoStatus.Waiting)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, ClipVideoStatus.Ready).SetProperty(x => x.Version, x => x.Version + 1).SetProperty(x => x.ClaimedAt, (DateTime?)null)
                    .SetProperty(x => x.Attempts, 0).SetProperty(x => x.Wish, (string?)null)
                    .SetProperty(x => x.Note, "Someone changed a clip while the AI was choosing, so its answer wasn't used."), CancellationToken.None);
            return false;
        }
        log.LogInformation("Clips for {Workspace}: {Count} picks, {Held} held", seen.WorkspaceId, picks.Picks.Count, picks.Picks.Count(p => p.Problem is not null));
        return true;
    }

    // ---- what people do ----

    public async Task<ClipVideo> PickAgainAsync(Guid videoId, int version, string? wish, CancellationToken ct)
    {
        var v = await VideoAsync(videoId, ct);
        if (v.Version != version) throw new ContentRefused(409, Stale);
        if (v.Status == ClipVideoStatus.Waiting) throw new ContentRefused(409, "The AI is choosing already. Wait a moment.");
        if (!picker.Enabled) throw new ContentRefused(409, "AI is off.");
        (v.Status, v.Wish, v.ClaimedAt, v.Attempts, v.Version) = (ClipVideoStatus.Waiting, string.IsNullOrWhiteSpace(wish) ? null : ContentRules.Cut(wish.Trim(), ContentRules.MaxWish), null, 0, v.Version + 1);
        await SaveAsync(ct);
        return v;
    }

    public async Task RemoveAsync(Guid videoId, CancellationToken ct)
    {
        db.ClipVideos.Remove(await VideoAsync(videoId, ct));   // its clips go with it
        await SaveAsync(ct);
    }

    public async Task<Clip> AddClipAsync(Guid videoId, ClipText t, CancellationToken ct)
    {
        var v = await VideoAsync(videoId, ct);
        Check(v, t);
        if (await db.Clips.CountAsync(c => c.VideoId == videoId, ct) >= 40) throw new ContentRefused(409, "A video has at most 40 clips.");
        var c = new Clip { VideoId = v.Id, By = "person", CreatedAt = Now, UpdatedAt = Now };
        Put(c, t);
        db.Clips.Add(c);
        await db.SaveChangesAsync(ct);
        return c;
    }

    public async Task<Clip> EditAsync(Guid id, int version, ClipText t, CancellationToken ct)
    {
        var c = await ClipAsync(id, version, ct);
        Need(c, "changed", ContentStatus.Draft, ContentStatus.Approved);
        Check(await VideoAsync(c.VideoId, ct), t);
        if (Text(c) == t) throw new ContentRefused(400, "Nothing was changed.");
        Put(c, t);
        // the person who changed it has read it: the machine's objection was about the old words
        (c.Status, c.By, c.Problem, c.Note, c.CheckedBy, c.DecidedBy, c.DecidedAt) = (ContentStatus.Draft, c.By.StartsWith("ai") ? "ai, edited" : "person", null, null, null, null, null);
        return await TouchAsync(c, ct);
    }

    public async Task<Clip> ActAsync(Guid id, int version, string action, string by, CancellationToken ct)
    {
        var c = await ClipAsync(id, version, ct);
        switch (action)
        {
            case "approve":
                Need(c, "approved", ContentStatus.Draft);
                if (c.Problem is not null) throw new ContentRefused(409, "This clip is held. Edit it, or have the AI choose again.");
                Decide(c, ContentStatus.Approved, by);
                break;
            case "posted":
                Need(c, "marked as posted", ContentStatus.Approved);
                Decide(c, ContentStatus.Posted, by);
                break;
            case "skip":
                Need(c, "skipped", ContentStatus.Draft, ContentStatus.Approved);
                Decide(c, ContentStatus.Skipped, by);
                break;
            case "reopen":   // one step back
                Need(c, "taken back", ContentStatus.Posted, ContentStatus.Approved, ContentStatus.Skipped);
                if (c.Status == ContentStatus.Posted) Decide(c, ContentStatus.Approved, by);
                else (c.Status, c.DecidedBy, c.DecidedAt) = (ContentStatus.Draft, null, null);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
        return await TouchAsync(c, ct);
    }

    public static ClipText Text(Clip c) => new(c.FromLine, c.ToLine, c.Title, c.Hook, c.Caption, c.Hashtags);

    private static void Put(Clip c, ClipText t) => (c.FromLine, c.ToLine, c.Title, c.Hook, c.Caption, c.Hashtags) = (t.From, t.To, t.Title, t.Hook, t.Caption, t.Hashtags);

    private static void Check(ClipVideo v, ClipText t)
    {
        if ((ClipRules.CutProblem(ClipRules.Read(v.Transcript), t.From, t.To) ?? ClipRules.ShapeProblem(t)) is { } problem) throw new ContentRefused(400, problem);
    }

    private static void Need(Clip c, string what, params ContentStatus[] from)
    {
        if (!from.Contains(c.Status)) throw new ContentRefused(409, $"A clip that is {c.Status.ToString().ToLowerInvariant()} can't be {what}.");
    }

    private void Decide(Clip c, ContentStatus to, string by) => (c.Status, c.DecidedBy, c.DecidedAt) = (to, ContentRules.Cut(by, 80), Now);

    private async Task<ClipVideo> VideoAsync(Guid id, CancellationToken ct) => await db.ClipVideos.SingleOrDefaultAsync(v => v.Id == id, ct) ?? throw new ContentRefused(404, "Video not found.");

    private async Task<Clip> ClipAsync(Guid id, int version, CancellationToken ct)
    {
        var c = await db.Clips.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ContentRefused(404, "Clip not found.");
        return c.Version == version ? c : throw new ContentRefused(409, Stale);
    }

    private async Task<Clip> TouchAsync(Clip c, CancellationToken ct)
    {
        (c.Version, c.UpdatedAt) = (c.Version + 1, Now);
        await SaveAsync(ct);
        return c;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ContentRefused(409, Stale); }
    }
}
