using System.Threading.Channels;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Scoring;

/// A lead whose band changed and whose one-line reason the AI should write, off the request path.
public sealed record ExplainJob(Guid WorkspaceId, Guid LeadId);

/// In-memory queue between requests and ScoreWorker. Bounded: when it is full, new jobs are dropped
/// and those leads keep their rules line, so a burst of imports can never build up AI cost.
public sealed class ExplainQueue
{
    private readonly Channel<ExplainJob> channel = Channel.CreateBounded<ExplainJob>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public bool TryAdd(ExplainJob job) => channel.Writer.TryWrite(job);
    public IAsyncEnumerable<ExplainJob> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

/// Scores leads in the current workspace. Called after intake, lead and contact edits, rule changes,
/// the Rescore buttons and the hourly refresh (for "new in the last N days" rules).
/// The reason line is the rules line; when the band changes and AI is on, ScoreWorker replaces it with an AI sentence.
public sealed class ScoringService(CrmDb db, WorkspaceAccess access, TimeProvider clock, ExplainQueue queue, IScoreExplainer explainer)
{
    public const string ByRules = "rules";
    public const string ByAi = "ai";

    /// Rescores one lead. askAi: queue an AI reason when the band changed (or always, with force).
    public async Task<ScoreResult?> RescoreLeadAsync(Guid leadId, bool askAi, CancellationToken ct, bool force = false)
    {
        var done = await RescoreAsync(l => l.Id == leadId, askAi, force, ct);
        return done.Count == 0 ? null : done[0];
    }

    /// Rescores every open lead of one contact (its tags, email or phone changed).
    public async Task<int> RescoreContactAsync(Guid contactId, CancellationToken ct) =>
        (await RescoreAsync(l => l.ContactId == contactId && l.Stage!.Kind == StageKind.Open, askAi: true, force: false, ct)).Count;

    /// Rescores open leads, all of them or only those scored before <paramref name="scoredBefore"/>. Rules lines only.
    public async Task<int> RescoreOpenAsync(CancellationToken ct, DateTime? scoredBefore = null)
    {
        var count = 0;
        // In batches, so a big workspace never loads every lead at once. Each lead touched gets ScoredAt = now,
        // which is after the cutoff, so the next batch moves past it.
        var cutoff = scoredBefore ?? clock.GetUtcNow().UtcDateTime;
        while (true)
        {
            var batch = await RescoreAsync(l => l.Stage!.Kind == StageKind.Open && (l.ScoredAt == null || l.ScoredAt < cutoff),
                askAi: false, force: false, ct, take: 500);
            count += batch.Count;
            if (batch.Count < 500 || count >= 20_000) return count;
            db.ChangeTracker.Clear();
        }
    }

    /// The live breakdown for the lead page: which rules match now and what they add up to.
    public async Task<(ScoreResult Result, Workspace Workspace)?> BreakdownAsync(Guid leadId, CancellationToken ct)
    {
        var lead = await db.Leads.AsNoTracking().Include(l => l.Contact).FirstOrDefaultAsync(l => l.Id == leadId, ct);
        if (lead is null) return null;
        var ws = await WorkspaceAsync(ct);
        var rules = await db.ScoringRules.AsNoTracking().ToListAsync(ct);
        return (LeadScorer.Score(rules, Facts(lead), ws.HotAt, ws.WarmAt, clock.GetUtcNow().UtcDateTime), ws);
    }

    private async Task<List<ScoreResult>> RescoreAsync(System.Linq.Expressions.Expression<Func<Lead, bool>> which,
        bool askAi, bool force, CancellationToken ct, int take = 500)
    {
        var ws = await WorkspaceAsync(ct);
        var rules = await db.ScoringRules.AsNoTracking().ToListAsync(ct);
        // Whole workspace, not only what a seat can see: a seat's edit to a contact can move another seat's lead.
        var leads = await db.Leads.IgnoreQueryFilters().Include(l => l.Contact)
            .Where(l => l.WorkspaceId == ws.Id).Where(which)
            .OrderBy(l => l.Id).Take(take).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var results = new List<ScoreResult>(leads.Count);
        var explain = new List<Guid>();
        foreach (var lead in leads)
        {
            var r = LeadScorer.Score(rules, Facts(lead), ws.HotAt, ws.WarmAt, now);
            var bandChanged = Apply(lead, r, now);
            if (askAi && explainer.Enabled && (bandChanged || force)) explain.Add(lead.Id);
            results.Add(r);
        }
        if (leads.Count > 0) await db.SaveChangesAsync(ct);
        foreach (var id in explain) queue.TryAdd(new ExplainJob(ws.Id, id));
        return results;
    }

    /// Writes the result onto the lead. Returns true when the band or score moved (or it was never scored).
    /// An AI reason is kept while the score stays the same; a rules reason is always refreshed, since labels can change.
    internal static bool Apply(Lead lead, ScoreResult r, DateTime now)
    {
        var changed = lead.ScoredAt is null || lead.Score != r.Score || lead.Temperature != r.Temperature;
        lead.Score = r.Score;
        lead.Temperature = r.Temperature;
        lead.ScoredAt = now;
        if (changed || lead.ScoreReasonBy != ByAi || lead.ScoreReason is null)
        {
            lead.ScoreReason = LeadScorer.Reason(r);
            lead.ScoreReasonBy = ByRules;
        }
        return changed;
    }

    internal static LeadFacts Facts(Lead l) => new(
        l.Source, l.Contact?.Source ?? "", l.Contact?.Tags ?? [], l.Title, l.Notes, l.Value,
        l.Contact?.Email is not null, l.Contact?.Phone is not null, l.CreatedAt);

    private Task<Workspace> WorkspaceAsync(CancellationToken ct) =>
        db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
}
