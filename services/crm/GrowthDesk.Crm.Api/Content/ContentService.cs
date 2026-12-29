using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Content;

/// A request that can't be done. Status is the HTTP status.
public sealed class ContentRefused(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// Day 33: plans a week, writes what waits, and keeps the rules for who may change what when. The caller sets the workspace.
public sealed class ContentService(CrmDb db, ContentWriter writer, TimeProvider clock, ILogger<ContentService> log)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// One waiting post for every slot of the week that is still to come. Planned twice, it adds nothing the second time.
    public async Task<int> PlanAsync(Workspace ws, DateOnly week, string by, CancellationToken ct)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(Now, BookingRules.Zone(ws));
        var today = DateOnly.FromDateTime(local);
        if (ContentRules.WeekProblem(week, today) is { } problem) throw new ContentRefused(400, problem);
        var slots = await db.ContentSlots.AsNoTracking().ToListAsync(ct);
        if (slots.Count == 0) throw new ContentRefused(409, "The weekly rhythm has no slots yet. Add one first.");
        var coming = slots.Select(s => (Slot: s, Day: ContentRules.DayIn(week, s.Day)))
            .Where(x => x.Day > today || x.Day == today && x.Slot.Hour > local.Hour).ToList();
        if (coming.Count == 0) throw new ContentRefused(409, "Every slot of this week is over. Plan the next week.");
        var last = week.AddDays(6);
        var have = (await db.ContentPosts.AsNoTracking().Where(p => p.Day >= week && p.Day <= last).Select(p => new { p.SlotId, p.Day }).ToListAsync(ct))
            .Select(p => (p.SlotId, p.Day)).ToHashSet();
        var posts = coming.Where(x => !have.Contains((x.Slot.Id, x.Day))).Select(x => new ContentPost
        {
            SlotId = x.Slot.Id, Day = x.Day, Hour = x.Slot.Hour, Channel = x.Slot.Channel, Format = x.Slot.Format, Language = x.Slot.Language,
            Theme = x.Slot.Theme, Status = ContentStatus.Waiting, CreatedAt = Now, UpdatedAt = Now, PlannedBy = ContentRules.Cut(by, 80),
        }).ToList();
        if (posts.Count == 0) return 0;
        db.ContentPosts.AddRange(posts);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ContentRefused(409, "Someone else is planning this week right now.");
        }
        return posts.Count;
    }

    /// Writes the waiting posts of this workspace, one after another. A claim that is five minutes old was cut off and is taken again.
    public async Task<int> WorkAsync(Workspace ws, CancellationToken ct)
    {
        var done = 0;
        while (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var stale = Now - ContentRules.Lease;
            var next = await db.ContentPosts.AsNoTracking().Where(p => p.Status == ContentStatus.Waiting && (p.ClaimedAt == null || p.ClaimedAt <= stale))
                .OrderBy(p => p.Day).ThenBy(p => p.Hour).ThenBy(p => p.Id).FirstOrDefaultAsync(ct);
            if (next is null) return done;
            var claimed = await db.ContentPosts.Where(p => p.Id == next.Id && p.Version == next.Version && p.Status == ContentStatus.Waiting
                    && (p.ClaimedAt == null || p.ClaimedAt <= stale))
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.ClaimedAt, Now).SetProperty(p => p.Attempts, p => p.Attempts + 1), ct);
            if (claimed == 0) continue;   // another copy of the service was faster
            var draft = next.Attempts >= ContentRules.MaxAttempts
                ? new ContentDraft(null, null, "Writing this one was cut off three times. Have it written again, or write it yourself.", null, null, null)
                : await writer.WriteAsync(await BriefAsync(ws, next, ct), ct);
            if (await FinishAsync(next, draft)) done++;
        }
        return done;
    }

    private async Task<ContentBrief> BriefAsync(Workspace ws, ContentPost p, CancellationToken ct)
    {
        var recent = await db.ContentPosts.AsNoTracking().Where(x => x.Topic != "" && x.Id != p.Id).OrderByDescending(x => x.UpdatedAt).Take(12).Select(x => x.Topic).ToListAsync(ct);
        if (p.Wish is null && p.Topic.Length > 0) recent.Insert(0, p.Topic);   // "write again" without a wish: another topic, please
        var products = await db.Products.AsNoTracking().Where(x => x.Status == "active" && x.DeletedAt == null).OrderBy(x => x.Title).Take(12).Select(x => x.Title).ToListAsync(ct);
        var monday = ContentRules.Monday(p.Day);
        var sunday = monday.AddDays(6);
        var others = await db.ContentPosts.AsNoTracking().Where(x => x.Id != p.Id && x.Day >= monday && x.Day <= sunday && x.Theme != p.Theme)
            .Select(x => x.Theme).Distinct().Take(ContentRules.MaxSlots).ToListAsync(ct);
        return new(ws.Name, ws.Industry, ws.AiTone, ws.ContentFacts, products, p.Day, p.Channel, p.Format, p.Language, p.Theme, recent,
            p.Wish is null || p.Caption.Length == 0 ? p.Wish : $"{p.Wish}\nThe text it is about:\n{p.Caption}", others);
    }

    /// Not cancelled at shutdown: the AI has been paid. False when someone skipped or changed the post in the meantime; their word counts.
    private async Task<bool> FinishAsync(ContentPost seen, ContentDraft d)
    {
        var p = await db.ContentPosts.SingleOrDefaultAsync(x => x.Id == seen.Id && x.Version == seen.Version && x.Status == ContentStatus.Waiting, CancellationToken.None);
        if (p is null) return false;
        if (d.Text is { } t)   // else the text from before stays, if there was one
        {
            (p.Topic, p.Caption, p.Hashtags, p.Script) = (t.Topic, t.Caption, t.Hashtags, ContentRules.Save(t.Script));
            (p.By, p.Problem, p.Model, p.CheckedBy) = ("ai", d.Problem, d.Model, d.CheckedBy);
        }
        if (d.CostUsd is { } cost) p.AiCostUsd = (p.AiCostUsd ?? 0) + cost;
        (p.Status, p.Note, p.Wish, p.ClaimedAt, p.Attempts) = (ContentStatus.Draft, d.Note, null, null, 0);
        Touch(p);
        try { await db.SaveChangesAsync(CancellationToken.None); }
        catch (DbUpdateConcurrencyException) { return false; }
        log.LogInformation("Content for {Workspace}, {Channel} on {Day}: {State}", seen.WorkspaceId, p.Channel, p.Day,
            d.Text is null ? "not written" : d.Problem is null ? "draft" : "held");
        return true;
    }

    // ---- what people do ----

    public Task<ContentPost> EditAsync(Guid id, int version, ContentText t, CancellationToken ct) => ChangeAsync(id, version, p =>
    {
        Need(p, "changed", ContentStatus.Draft, ContentStatus.Approved);
        if (ContentRules.ShapeProblem(t, p.Channel, p.Format) is { } problem) throw new ContentRefused(400, problem);
        var script = ContentRules.Save(t.Script);
        if ((p.Topic, p.Caption, p.Hashtags, p.Script) == (t.Topic, t.Caption, t.Hashtags, script)) throw new ContentRefused(400, "Nothing was changed.");
        (p.Topic, p.Caption, p.Hashtags, p.Script) = (t.Topic, t.Caption, t.Hashtags, script);
        // the person who changed it has read it: the machine's objection and its check were about the old words
        (p.Status, p.By, p.Problem, p.Note, p.CheckedBy, p.DecidedBy, p.DecidedAt) = (ContentStatus.Draft, p.By.StartsWith("ai") ? "ai, edited" : "person", null, null, null, null, null);
    }, ct);

    public Task<ContentPost> ApproveAsync(Guid id, int version, string by, CancellationToken ct) => ChangeAsync(id, version, p =>
    {
        Need(p, "approved", ContentStatus.Draft);
        if (p.Problem is not null) throw new ContentRefused(409, "This draft is held. Edit it, or have it written again.");
        if (ContentRules.ShapeProblem(Text(p), p.Channel, p.Format) is { } problem) throw new ContentRefused(409, problem);
        Decide(p, ContentStatus.Approved, by);
    }, ct);

    public Task<ContentPost> PostedAsync(Guid id, int version, string by, CancellationToken ct) => ChangeAsync(id, version, p =>
    {
        Need(p, "marked as posted", ContentStatus.Approved);
        Decide(p, ContentStatus.Posted, by);
    }, ct);

    public Task<ContentPost> SkipAsync(Guid id, int version, string by, CancellationToken ct) => ChangeAsync(id, version, p =>
    {
        Need(p, "skipped", ContentStatus.Waiting, ContentStatus.Draft, ContentStatus.Approved);
        p.ClaimedAt = null;
        Decide(p, ContentStatus.Skipped, by);
    }, ct);

    /// One step back: posted by mistake is approved again, approved or skipped is a draft again.
    public Task<ContentPost> ReopenAsync(Guid id, int version, string by, CancellationToken ct) => ChangeAsync(id, version, p =>
    {
        Need(p, "taken back", ContentStatus.Posted, ContentStatus.Approved, ContentStatus.Skipped);
        if (p.Status == ContentStatus.Posted) Decide(p, ContentStatus.Approved, by);
        else (p.Status, p.DecidedBy, p.DecidedAt) = (ContentStatus.Draft, null, null);
    }, ct);

    public Task<ContentPost> RewriteAsync(Guid id, int version, string? wish, CancellationToken ct) => ChangeAsync(id, version, p =>
    {
        Need(p, "written again", ContentStatus.Draft);
        if (!writer.Enabled) throw new ContentRefused(409, "AI is off.");
        (p.Status, p.Wish, p.ClaimedAt, p.Attempts) = (ContentStatus.Waiting, string.IsNullOrWhiteSpace(wish) ? null : ContentRules.Cut(wish.Trim(), ContentRules.MaxWish), null, 0);
    }, ct);

    public static ContentText Text(ContentPost p) => new(p.Topic, p.Caption, p.Hashtags, ContentRules.Read(p.Script));

    private static void Need(ContentPost p, string what, params ContentStatus[] from)
    {
        if (!from.Contains(p.Status)) throw new ContentRefused(409, p.Status == ContentStatus.Waiting ? "It is being written. Wait a moment." : $"A post that is {p.Status.ToString().ToLowerInvariant()} can't be {what}.");
    }

    private void Decide(ContentPost p, ContentStatus to, string by) => (p.Status, p.DecidedBy, p.DecidedAt) = (to, ContentRules.Cut(by, 80), Now);

    private void Touch(ContentPost p) => (p.Version, p.UpdatedAt) = (p.Version + 1, Now);

    private async Task<ContentPost> ChangeAsync(Guid id, int version, Action<ContentPost> change, CancellationToken ct)
    {
        var p = await db.ContentPosts.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ContentRefused(404, "Post not found.");
        const string Stale = "This post has changed since you opened it. Look at it again.";
        if (p.Version != version) throw new ContentRefused(409, Stale);
        change(p);
        Touch(p);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ContentRefused(409, Stale); }
        return p;
    }
}
