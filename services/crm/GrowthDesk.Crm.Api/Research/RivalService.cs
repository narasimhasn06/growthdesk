using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using GrowthDesk.Crm.Api.WarRoom;

namespace GrowthDesk.Crm.Api.Research;

/// Day 35: keeps the competitors, what their pages said each week, and the weekly summary. The caller sets the workspace.
public sealed class RivalService(CrmDb db, IPageReader reader, SiteCrawler crawler, ResearchWriter writer, TimeProvider clock, ILogger<RivalService> log)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    public static DateOnly Week(Workspace ws, DateTime now) => ContentRules.Monday(BookingRules.Today(ws, now));

    // ---- what people do ----

    public async Task<Rival> SaveAsync(Guid? id, string? name, IReadOnlyList<string?>? addresses, string by, CancellationToken ct)
    {
        name = HtmlPage.Squeeze(name ?? "");
        if (name.Length is < 2 or > 80) throw new ContentRefused(400, "Give the competitor a name of 2 to 80 characters.");
        List<string> pages = [];
        foreach (var typed in (addresses ?? []).Where(a => !string.IsNullOrWhiteSpace(a)))
        {
            var (url, problem) = PublicAddress.Read(typed);
            if (url is null) throw new ContentRefused(400, $"{ContentRules.Cut(typed!.Trim(), 80)}: {problem}");
            if (!pages.Contains(url.ToString())) pages.Add(url.ToString());
        }
        if (pages.Count is 0 or > RivalRules.MaxPages) throw new ContentRefused(400, $"Give one to {RivalRules.MaxPages} pages, such as the prices or the offers.");
        Rival r;
        if (id is { } known) r = await RivalAsync(known, ct);
        else
        {
            if (await db.Rivals.CountAsync(ct) >= RivalRules.MaxRivals) throw new ContentRefused(409, $"A workspace follows at most {RivalRules.MaxRivals} competitors. Remove one first.");
            db.Rivals.Add(r = new() { CreatedAt = Now, AddedBy = ContentRules.Cut(by, 80) });
        }
        (r.Name, r.Pages) = (name, RivalRules.Save(pages));
        await db.SaveChangesAsync(ct);
        return r;
    }

    public async Task RemoveAsync(Guid id, CancellationToken ct)
    {
        db.Rivals.Remove(await RivalAsync(id, ct));   // what its pages said goes with it; the summaries stay
        await db.SaveChangesAsync(ct);
    }

    /// This week's summary, made now, or made again.
    public async Task ReadNowAsync(Workspace ws, string by, CancellationToken ct)
    {
        if (!await db.Rivals.AnyAsync(ct)) throw new ContentRefused(409, "Add a competitor first.");
        var week = Week(ws, Now);
        var r = await db.RivalReports.SingleOrDefaultAsync(x => x.Week == week, ct);
        if (r is null) db.RivalReports.Add(r = new() { Week = week });
        else if (r.Status == ResearchStatus.Waiting) throw new ContentRefused(409, "They are being read already. Wait a moment.");
        else if (r.At > Now - SeoService.Rest && RivalRules.Read<RivalPage>(r.Changes).Any(p => !DemoSites.Has(new Uri(p.Url).Host)))
            throw new ContentRefused(409, "They were read a moment ago. Give the websites two minutes.");
        (r.Status, r.ClaimedAt, r.Attempts, r.By, r.Version) = (ResearchStatus.Waiting, null, 0, ContentRules.Cut(by, 80), r.Version + 1);
        await SaveReportAsync(ct);
    }

    /// Monday from 7 in the workspace's own time, or as soon as the service runs again after that. Once a week.
    public async Task<bool> PlanAsync(Workspace ws, CancellationToken ct)
    {
        if (!ws.RivalsWeekly || ws.IsPaused(PauseRules.Rivals) || !RivalRules.IsDue(TimeZoneInfo.ConvertTimeFromUtc(Now, BookingRules.Zone(ws)))) return false;
        var week = Week(ws, Now);
        if (await db.RivalReports.AnyAsync(r => r.Week == week, ct) || !await db.Rivals.AnyAsync(ct)) return false;
        db.RivalReports.Add(new() { Week = week, Status = ResearchStatus.Waiting, By = "Every Monday" });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { db.ChangeTracker.Clear(); }   // another copy was faster
        return true;
    }

    // ---- the worker ----

    public async Task<int> WorkAsync(Workspace ws, CancellationToken ct)
    {
        var done = 0;
        while (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var stale = Now - SeoService.Lease;
            var next = await db.RivalReports.AsNoTracking().Where(r => r.Status == ResearchStatus.Waiting && (r.ClaimedAt == null || r.ClaimedAt <= stale)).OrderBy(r => r.Week).FirstOrDefaultAsync(ct);
            if (next is null) return done;
            var claimed = await db.RivalReports.Where(r => r.Id == next.Id && r.Version == next.Version && r.Status == ResearchStatus.Waiting && (r.ClaimedAt == null || r.ClaimedAt <= stale))
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.ClaimedAt, Now).SetProperty(r => r.Attempts, r => r.Attempts + 1), ct);
            if (claimed == 0) continue;
            var cutOff = next.Attempts >= ContentRules.MaxAttempts;
            var pages = cutOff ? [] : await ReadAllAsync(next.Week, ct);
            var points = cutOff ? new([], "Reading was cut off three times. Try again later.", null, null, null) : await writer.PointsAsync(ws.Name, ws.Industry, pages, ct);
            if (await FinishAsync(next, pages, points)) done++;
        }
        return done;
    }

    private async Task<List<RivalPage>> ReadAllAsync(DateOnly week, CancellationToken ct)
    {
        List<RivalPage> all = [];
        foreach (var rival in await db.Rivals.AsNoTracking().OrderBy(r => r.Name).ThenBy(r => r.Id).ToListAsync(ct))
        {
            var robots = new Dictionary<string, (RobotsTxt? Robots, string? Trouble)>();
            foreach (var address in RivalRules.Read<string>(rival.Pages))
            {
                var url = new Uri(address);
                if (!robots.TryGetValue(url.Host, out var r)) robots[url.Host] = r = await crawler.RobotsAsync(url, ct);
                var problem = r.Trouble ?? (r.Robots?.Allows(PageReader.Agent, url.PathAndQuery) == false ? "Its robots.txt asks robots like ours not to read this page." : null);
                List<string> lines = [];
                if (problem is null)
                {
                    await crawler.PauseAsync(url, ct);
                    var answer = await reader.GetAsync(url, ct);
                    problem = answer.Problem ?? (answer.Ok ? null : $"The page answered {answer.Status}.");
                    // a link can lead to another website, which has a robots.txt of its own
                    if (problem is null && !answer.Url.Host.Equals(url.Host, StringComparison.OrdinalIgnoreCase))
                    {
                        var other = await crawler.RobotsAsync(answer.Url, ct);
                        problem = other.Trouble ?? (other.Robots?.Allows(PageReader.Agent, answer.Url.PathAndQuery) == false ? "Its robots.txt asks robots like ours not to read this page." : null);
                    }
                    if (problem is null) lines = RivalRules.Lines(HtmlPage.Parse(answer.Body));
                    if (problem is null && lines.Count == 0) problem = "There is no text on the page without running its scripts.";
                }
                if (problem is not null) { all.Add(new(rival.Id, rival.Name, address, null, [], [], [], problem)); continue; }   // the last good reading stays
                var before = await db.RivalReadings.AsNoTracking().Where(x => x.RivalId == rival.Id && x.Url == address && x.Week < week).OrderByDescending(x => x.Week).FirstOrDefaultAsync(ct);
                var (added, removed) = before is null ? ([], []) : RivalRules.Compare(RivalRules.Read<string>(before.Lines), lines);
                all.Add(new(rival.Id, rival.Name, address, before?.Week, added, removed, before is null ? [.. lines.Take(RivalRules.MaxNow)] : [], null));
                await KeepAsync(rival.Id, address, week, lines, ct);
            }
        }
        return all;
    }

    private async Task KeepAsync(Guid rival, string address, DateOnly week, List<string> lines, CancellationToken ct)
    {
        var text = RivalRules.Save(lines);
        if (await db.RivalReadings.Where(x => x.RivalId == rival && x.Url == address && x.Week == week).ExecuteUpdateAsync(u => u.SetProperty(x => x.Lines, text).SetProperty(x => x.At, Now), ct) > 0) return;
        db.RivalReadings.Add(new() { RivalId = rival, Url = address, Week = week, Lines = text, At = Now });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { /* the competitor was removed while it was read */ }
        db.ChangeTracker.Clear();
    }

    private async Task<bool> FinishAsync(RivalReport seen, List<RivalPage> pages, PointsResult points)
    {
        db.ChangeTracker.Clear();
        var r = await db.RivalReports.SingleOrDefaultAsync(x => x.Id == seen.Id && x.Version == seen.Version && x.Status == ResearchStatus.Waiting, CancellationToken.None);
        if (r is null) return false;
        (r.Changes, r.Points, r.Note, r.Model, r.CheckedBy, r.AiCostUsd) = (RivalRules.Save(pages), RivalRules.Save(points.Points), points.Note, points.Model, points.CheckedBy, points.CostUsd);
        (r.Status, r.At, r.ClaimedAt, r.Attempts, r.Version) = (ResearchStatus.Ready, Now, null, 0, r.Version + 1);
        try { await db.SaveChangesAsync(CancellationToken.None); }
        catch (DbUpdateConcurrencyException) { return false; }
        var old = r.Week.AddDays(-7 * RivalRules.WeeksKept);
        await db.RivalReadings.Where(x => x.Week < old).ExecuteDeleteAsync(CancellationToken.None);
        await db.RivalReports.Where(x => x.Week < old).ExecuteDeleteAsync(CancellationToken.None);
        log.LogInformation("Competitors for {Workspace}: {Pages} pages, {Unread} not read, {Points} points", seen.WorkspaceId, pages.Count, pages.Count(p => p.Problem is not null), points.Points.Count);
        return true;
    }

    private async Task<Rival> RivalAsync(Guid id, CancellationToken ct) => await db.Rivals.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new ContentRefused(404, "Competitor not found.");

    private async Task SaveReportAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new ContentRefused(409, "Someone else has just started this."); }
    }
}
