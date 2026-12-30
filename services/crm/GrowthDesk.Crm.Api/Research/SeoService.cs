using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Research;

/// What is kept of a page in a check.
public sealed record SeoPageRow(string Path, int Status, int Words, string? Title, string? Problem);

/// Day 35: keeps the websites of a workspace and their checks. The caller sets the workspace.
public sealed class SeoService(CrmDb db, SiteCrawler crawler, ResearchWriter writer, TimeProvider clock, ILogger<SeoService> log)
{
    public const int MaxSites = 5, ChecksKept = 12;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(20), Rest = TimeSpan.FromMinutes(2);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<SeoSite> AddAsync(string? address, string by, CancellationToken ct)
    {
        var (url, problem) = PublicAddress.Read(address);
        if (url is null) throw new ContentRefused(400, problem!);
        var text = url.ToString();
        if (await db.SeoSites.AnyAsync(s => s.Address == text, ct)) throw new ContentRefused(409, "This website is in the list already.");
        if (await db.SeoSites.CountAsync(ct) >= MaxSites) throw new ContentRefused(409, $"A workspace keeps at most {MaxSites} websites. Remove one first.");
        var s = new SeoSite { Address = text, Status = ResearchStatus.Waiting, CreatedAt = Now, AddedBy = ContentRules.Cut(by, 80) };
        db.SeoSites.Add(s);
        await db.SaveChangesAsync(ct);
        return s;
    }

    public async Task CheckAgainAsync(Guid id, CancellationToken ct)
    {
        var s = await SiteAsync(id, ct);
        if (s.Status == ResearchStatus.Waiting) throw new ContentRefused(409, "It is being checked already. Wait a moment.");
        var last = await db.SeoAudits.Where(a => a.SiteId == id).MaxAsync(a => (DateTime?)a.At, ct);
        if (last > Now - Rest && !DemoSites.Has(new Uri(s.Address).Host)) throw new ContentRefused(409, "It was checked a moment ago. Give the website two minutes.");
        (s.Status, s.ClaimedAt, s.Attempts, s.Version) = (ResearchStatus.Waiting, null, 0, s.Version + 1);
        await SaveAsync(ct);
    }

    public async Task RemoveAsync(Guid id, CancellationToken ct)
    {
        db.SeoSites.Remove(await SiteAsync(id, ct));   // its checks go with it
        await SaveAsync(ct);
    }

    /// A finding the team has decided to live with. It stays aside in later checks.
    public async Task SetAsideAsync(Guid id, string? key, bool aside, CancellationToken ct)
    {
        var s = await SiteAsync(id, ct);
        var keys = RivalRules.Read<string>(s.Aside);
        if (aside)
        {
            var last = await db.SeoAudits.AsNoTracking().Where(a => a.SiteId == id).OrderByDescending(a => a.At).FirstOrDefaultAsync(ct);
            if (last is null || !RivalRules.Read<Finding>(last.Findings).Any(f => f.Key == key)) throw new ContentRefused(404, "Finding not found.");
            if (!keys.Contains(key!)) keys.Add(key!);
        }
        else keys.Remove(key ?? "");
        s.Aside = RivalRules.Save(keys);   // no new version: a check that is running doesn't mind
        await SaveAsync(ct);
    }

    /// Checks the waiting sites of this workspace, one after another. A claim older than the lease was cut off and is taken again.
    public async Task<int> WorkAsync(CancellationToken ct)
    {
        var done = 0;
        while (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var stale = Now - Lease;
            var next = await db.SeoSites.AsNoTracking().Where(s => s.Status == ResearchStatus.Waiting && (s.ClaimedAt == null || s.ClaimedAt <= stale)).OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (next is null) return done;
            var claimed = await db.SeoSites.Where(s => s.Id == next.Id && s.Version == next.Version && s.Status == ResearchStatus.Waiting && (s.ClaimedAt == null || s.ClaimedAt <= stale))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.ClaimedAt, Now).SetProperty(s => s.Attempts, s => s.Attempts + 1), ct);
            if (claimed == 0) continue;   // another copy of the service was faster
            var audit = new SeoAudit { SiteId = next.Id };
            if (next.Attempts >= ContentRules.MaxAttempts) audit.Problem = "The check was cut off three times. Try again later.";
            else await FillAsync(audit, new Uri(next.Address), ct);
            if (await FinishAsync(next, audit)) done++;
        }
        return done;
    }

    private async Task FillAsync(SeoAudit audit, Uri address, CancellationToken ct)
    {
        var site = await crawler.ReadAsync(address, ct);
        audit.Problem = site.Problem;
        if (site.Problem is not null) return;
        var findings = SeoRules.Check(site);
        audit.Pages = RivalRules.Save([.. site.Pages.Select(p => new SeoPageRow(p.Path, p.Status, p.Html?.Words ?? 0, p.Html?.Title is { } t ? ContentRules.Cut(t, 200) : null, p.Problem))]);
        audit.Findings = RivalRules.Save(findings);
        var needy = findings.Where(SeoRules.NeedsWords).Select(f => f.Page).ToHashSet();
        var words = await writer.WordsAsync([.. site.Pages.Where(p => p.Status == 200 && needy.Contains(p.Path))], ct);
        (audit.Words, audit.Note, audit.Model, audit.AiCostUsd) = (RivalRules.Save(words.Words), words.Note, words.Model, words.CostUsd);
    }

    /// Not cancelled at shutdown: the AI has been paid. False when the site was removed or changed in the meantime.
    private async Task<bool> FinishAsync(SeoSite seen, SeoAudit audit)
    {
        var s = await db.SeoSites.SingleOrDefaultAsync(x => x.Id == seen.Id && x.Version == seen.Version && x.Status == ResearchStatus.Waiting, CancellationToken.None);
        if (s is null) return false;
        audit.At = Now;
        db.SeoAudits.Add(audit);
        (s.Status, s.ClaimedAt, s.Attempts, s.Version) = (ResearchStatus.Ready, null, 0, s.Version + 1);
        try { await db.SaveChangesAsync(CancellationToken.None); }
        catch (DbUpdateException) { return false; }
        var old = await db.SeoAudits.Where(a => a.SiteId == s.Id).OrderByDescending(a => a.At).Skip(ChecksKept).Select(a => a.Id).ToListAsync(CancellationToken.None);
        if (old.Count > 0) await db.SeoAudits.Where(a => old.Contains(a.Id)).ExecuteDeleteAsync(CancellationToken.None);
        log.LogInformation("Website check for {Workspace}: {State}", seen.WorkspaceId, audit.Problem is null ? "done" : "not read");
        return true;
    }

    private async Task<SeoSite> SiteAsync(Guid id, CancellationToken ct) => await db.SeoSites.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new ContentRefused(404, "Website not found.");

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ContentRefused(409, "This has changed since you opened it. Look at it again."); }
    }
}
