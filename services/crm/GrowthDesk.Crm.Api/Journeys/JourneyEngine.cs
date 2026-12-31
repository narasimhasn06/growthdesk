using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Journeys;

public sealed record JourneyRunResult(int Enrolled, int StepsRun, int Stopped, int Completed)
{
    public static readonly JourneyRunResult None = new(0, 0, 0, 0);
    public JourneyRunResult Add(JourneyRunResult o) => new(Enrolled + o.Enrolled, StepsRun + o.StepsRun, Stopped + o.Stopped, Completed + o.Completed);
}

/// Day 9: runs the journeys (ADR 0005). Each pass, for every workspace with an active journey:
/// 1. enrol: stage moves (lead_stage_changes) and today's birthdays that match an active journey and happened after it
///    was switched on. A lead's first stage row is "lead created", whatever made it (form, API, the pipeline screen),
///    except a CSV import and the demo seed. Each event enrols once (TriggerKey), and never twice into one journey;
/// 2. advance: every enrolment whose next step is due. It stops first when the contact opted out or replied, or the
///    lead moved on; otherwise the step queues a message through the Day 5 send check (consent, texting hours, the
///    reply window) or posts a note to n8n for the team. The outbox worker does the sending.
public sealed class JourneyEngine(IServiceScopeFactory scopes, IConfiguration config, ILogger<JourneyEngine> log)
{
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(3);
    private const string DemoSeed = "Demo seed";
    private const string CsvImport = "Intake (csv)";

    public async Task<JourneyRunResult> RunOnceAsync(DateTime nowUtc, CancellationToken ct, Guid? onlyWorkspace = null)
    {
        List<Guid> workspaces;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            var active = await db.Journeys.IgnoreQueryFilters().Where(j => j.Active).Select(j => j.WorkspaceId).Distinct().ToListAsync(ct);
            var due = await db.JourneyEnrollments.IgnoreQueryFilters()
                .Where(e => e.Status == EnrollmentStatus.Active && e.NextAt <= nowUtc
                    && !db.Journeys.IgnoreQueryFilters().Any(j => j.Id == e.JourneyId && j.Active && j.PausedAt != null)).Select(e => e.WorkspaceId).Distinct().ToListAsync(ct);
            workspaces = active.Union(due).Where(id => onlyWorkspace is null || id == onlyWorkspace).ToList();
        }

        var total = JourneyRunResult.None;
        foreach (var id in workspaces)
        {
            try { total = total.Add(await RunWorkspaceAsync(id, nowUtc, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Journeys for workspace {Workspace} failed this pass: {Reason}", id, ex.Message);
            }
        }
        if (total.Enrolled + total.StepsRun + total.Stopped > 0)
            log.LogInformation("Journeys: {Enrolled} enrolled, {Steps} steps run, {Stopped} stopped, {Completed} completed",
                total.Enrolled, total.StepsRun, total.Stopped, total.Completed);
        return total;
    }

    private async Task<JourneyRunResult> RunWorkspaceAsync(Guid workspaceId, DateTime now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (ws is null) return JourneyRunResult.None;
        sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);

        var enrolled = await EnrollAsync(db, ws, now, ct);
        var (steps, stopped, completed) = await AdvanceAsync(sp, db, ws, now, ct);
        return new(enrolled, steps, stopped, completed);
    }

    // ---- 1. enrol ----

    private async Task<int> EnrollAsync(CrmDb db, Workspace ws, DateTime now, CancellationToken ct)
    {
        var journeys = await db.Journeys.AsNoTracking().Include(j => j.Steps).Where(j => j.Active && j.Steps.Count > 0).ToListAsync(ct);
        if (journeys.Count == 0) return 0;
        var since = now - Lookback;
        var from = journeys.Min(j => j.ActiveSince);
        if (from < since) from = since;
        var ids = journeys.Select(j => j.Id).ToList();

        var keys = (await db.JourneyEnrollments.AsNoTracking()
                .Where(e => ids.Contains(e.JourneyId) && e.StartedAt >= from.AddDays(-400))
                .Select(e => new { e.JourneyId, e.TriggerKey }).ToListAsync(ct))
            .Select(e => (e.JourneyId, e.TriggerKey)).ToHashSet();
        var busy = (await db.JourneyEnrollments.AsNoTracking()
                .Where(e => ids.Contains(e.JourneyId) && e.Status == EnrollmentStatus.Active)
                .Select(e => new { e.JourneyId, e.ContactId }).ToListAsync(ct))
            .Select(e => (e.JourneyId, e.ContactId)).ToHashSet();

        var added = new List<JourneyEnrollment>();
        void Enrol(Journey j, Guid contactId, Guid? leadId, Guid? stageId, string key, DateTime at)
        {
            if (keys.Contains((j.Id, key)) || busy.Contains((j.Id, contactId))) return;
            keys.Add((j.Id, key));
            busy.Add((j.Id, contactId));
            var first = j.Steps.OrderBy(s => s.Position).First();
            added.Add(new JourneyEnrollment
            {
                JourneyId = j.Id, ContactId = contactId, LeadId = leadId, StageIdAtStart = stageId, TriggerKey = key,
                Status = EnrollmentStatus.Active, NextStep = 0, NextAt = at.AddMinutes(first.DelayMinutes), StartedAt = now,
            });
        }

        // Stage moves, including the first stage of a new lead.
        var byChange = journeys.Where(j => j.Trigger != JourneyTrigger.Birthday).ToList();
        if (byChange.Count > 0)
        {
            var changes = await db.StageChanges.AsNoTracking()
                .Where(c => c.At >= from && c.At <= now && c.By != DemoSeed)
                .OrderBy(c => c.Id).Take(2000).ToListAsync(ct);
            if (changes.Count > 0)
            {
                var leadIds = changes.Select(c => c.LeadId).Distinct().ToList();
                var leads = await db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id))
                    .Select(l => new { l.Id, l.ContactId, l.PipelineId, Tags = l.Contact!.Tags, OptedOut = l.Contact.OptedOutAt != null })
                    .ToDictionaryAsync(l => l.Id, ct);
                foreach (var j in byChange)
                foreach (var c in changes)
                {
                    if (c.At < j.ActiveSince || !leads.TryGetValue(c.LeadId, out var lead) || lead.OptedOut) continue;
                    if (j.SkipImported && c.By == CsvImport) continue;
                    if (!HasTag(lead.Tags, j.TagFilter)) continue;
                    var match = j.Trigger == JourneyTrigger.LeadCreated
                        ? c.FromStageId == null && (j.PipelineId == null || j.PipelineId == lead.PipelineId)
                        : c.ToStageId == j.StageId;
                    if (match) Enrol(j, lead.ContactId, lead.Id, c.ToStageId, $"change:{c.Id}", c.At);
                }
            }
        }

        // Birthdays, by the workspace's calendar.
        // Day 36: not while paused. Resumed on the same day, the greeting still goes out; later it would be late.
        var byBirthday = journeys.Where(j => j.Trigger == JourneyTrigger.Birthday && j.PausedAt == null).ToList();
        if (byBirthday.Count > 0)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, ContactZones.FindOrUtc(ws.TimeZone)));
            var people = await db.Contacts.AsNoTracking().Where(c => c.Birthday != null && c.OptedOutAt == null)
                .Select(c => new { c.Id, c.Birthday, c.Tags }).ToListAsync(ct);
            // Greeted already this year (whatever the key looked like): never twice.
            var birthdayIds = byBirthday.Select(j => j.Id).ToList();
            var yearAgo = now.AddDays(-300);
            var greeted = (await db.JourneyEnrollments.AsNoTracking()
                    .Where(e => birthdayIds.Contains(e.JourneyId) && e.StartedAt >= yearAgo)
                    .Select(e => new { e.JourneyId, e.ContactId }).ToListAsync(ct))
                .Select(e => (e.JourneyId, e.ContactId)).ToHashSet();
            foreach (var j in byBirthday)
            foreach (var p in people.Where(p => JourneyRules.IsBirthday(p.Birthday!.Value, today) && HasTag(p.Tags, j.TagFilter)))
                if (!greeted.Contains((j.Id, p.Id)))
                    Enrol(j, p.Id, null, null, $"birthday:{today.Year}:{p.Id}", now);
        }

        if (added.Count == 0) return 0;
        db.JourneyEnrollments.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();   // another instance enrolled them at the same moment
            return 0;
        }
        return added.Count;
    }

    private static bool HasTag(IReadOnlyCollection<string> tags, string? wanted) =>
        string.IsNullOrWhiteSpace(wanted) || tags.Contains(wanted.Trim().ToLowerInvariant());

    // ---- 2. advance ----

    private async Task<(int Steps, int Stopped, int Completed)> AdvanceAsync(IServiceProvider sp, CrmDb db, Workspace ws, DateTime now,
        CancellationToken ct)
    {
        var due = await db.JourneyEnrollments
            .Where(e => e.Status == EnrollmentStatus.Active && e.NextAt <= now
                && !db.Journeys.Any(j => j.Id == e.JourneyId && j.Active && j.PausedAt != null))   // Day 36: held, not stopped
            .OrderBy(e => e.NextAt).Take(200).ToListAsync(ct);
        if (due.Count == 0) return (0, 0, 0);

        var journeyIds = due.Select(e => e.JourneyId).Distinct().ToList();
        var journeys = await db.Journeys.AsNoTracking().Include(j => j.Steps).Where(j => journeyIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        var members = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, ct);
        var consent = sp.GetRequiredService<ConsentService>();
        var inbox = sp.GetRequiredService<InboxService>();
        var notifier = sp.GetRequiredService<IJourneyNotifier>();
        int steps = 0, stopped = 0, completed = 0;

        foreach (var e in due)
        // Steps with no wait between them (a message, then "tell the team") all run in this pass.
        for (var guard = 0; guard < JourneyRules.MaxSteps && e.Status == EnrollmentStatus.Active && e.NextAt <= now; guard++)
        {
            var j = journeys.GetValueOrDefault(e.JourneyId);
            // Day 36: paused since this pass began
            if (j is { Active: true } && await db.Journeys.AnyAsync(x => x.Id == j.Id && x.PausedAt != null, ct)) break;
            var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == e.ContactId, ct);
            var lead = e.LeadId is { } lid ? await db.Leads.AsNoTracking().Include(l => l.Stage).FirstOrDefaultAsync(l => l.Id == lid, ct) : null;

            var why = j is null || !j.Active ? "The journey was switched off."
                : contact is null ? "The contact was removed."
                : contact.OptedOutAt is not null ? "They opted out."
                : e.LeadId is not null && lead is null ? "The lead was removed."
                : j.Trigger == JourneyTrigger.StageEntered && j.StopOnStageChange && lead is not null && lead.StageId != e.StageIdAtStart
                    ? $"The lead moved to {lead.Stage!.Name}."
                : j.StopOnReply && await db.InboxMessages.AsNoTracking()
                    .AnyAsync(m => m.ContactId == e.ContactId && m.Direction == MessageDirection.In && m.At > e.StartedAt, ct)
                    ? "They replied, so a person takes over."
                : null;
            var ordered = j?.Steps.OrderBy(s => s.Position).ToList() ?? [];
            if (why is null && e.NextStep >= ordered.Count) why = "The journey has fewer steps now.";
            if (why is not null)
            {
                End(e, EnrollmentStatus.Stopped, why, now);
                Log(db, e, "Stopped", why, now);
                stopped++;
                await db.SaveChangesAsync(ct);
                break;
            }

            var step = ordered[e.NextStep];
            var ownerId = lead?.AssignedMemberId ?? contact!.OwnerMemberId;
            var owner = ownerId is { } oid ? members.GetValueOrDefault(oid) : null;
            var context = new JourneyContext(contact!.FirstName, contact.LastName, ws.Name, JourneyRules.OwnerName(owner?.DisplayName),
                lead?.Title ?? "", lead?.Stage?.Name ?? "", ws.ReviewUrl);

            if (step.Action == JourneyAction.NotifyTeam)
            {
                var (outcome, detail) = await notifier.NotifyAsync(
                    JourneyNotice.For(ws, j!, step, e.NextStep + 1, context, contact, lead, owner, e.Id, config), ct);
                Log(db, e, outcome, detail, now);
            }
            else
            {
                var latest = await consent.LatestAsync(contact.Id, ct);
                var channel = JourneyRules.PickChannel(step.Channel, latest.ToDictionary(k => k.Key, v => v.Value.Status),
                    contact.Phone is not null, contact.Email is not null);
                var body = JourneyRules.Render(step.Body, context);
                var subject = channel == ConsentChannel.Email
                    ? JourneyRules.Render(string.IsNullOrWhiteSpace(step.Subject) ? $"A message from {ws.Name}" : step.Subject, context)
                    : null;
                var lastIn = await consent.LastInboundAsync(contact.Id, channel, ct);
                var (decision, _, _) = await consent.CheckAsync(contact, channel, now, ct, lastIn);
                var outbound = InboxService.NewOutbound(contact, channel, body, subject, $"Journey: {j!.Name}", decision, now);
                outbound.JourneyEnrollmentId = e.Id;
                if (channel == ConsentChannel.WhatsApp && !string.IsNullOrWhiteSpace(step.WhatsAppTemplate))
                {
                    outbound.TemplateName = step.WhatsAppTemplate.Trim();
                    outbound.TemplateLanguage = step.TemplateLanguage?.Trim();
                    outbound.TemplateParams = JourneyRules.TemplateValues(step.TemplateParams, context);
                }
                db.Outbound.Add(outbound);
                await inbox.AttachAsync(outbound, contact, ct);
                var outcome = decision.Verdict switch
                {
                    SendVerdict.Allowed => "Queued",
                    SendVerdict.Deferred => "Deferred",
                    _ => "Blocked",
                };
                Log(db, e, outcome, $"{SendPolicy.Name(channel)}: {decision.Reason}", now, outbound.Id);
            }
            steps++;

            e.NextStep++;
            if (e.NextStep >= ordered.Count)
            {
                End(e, EnrollmentStatus.Completed, "Every step ran.", now);
                completed++;
            }
            else e.NextAt = now.AddMinutes(ordered[e.NextStep].DelayMinutes);
            await db.SaveChangesAsync(ct);
        }
        return (steps, stopped, completed);
    }

    private static void End(JourneyEnrollment e, EnrollmentStatus status, string reason, DateTime now)
    {
        e.Status = status;
        e.EndedAt = now;
        e.EndReason = reason.Length <= 200 ? reason : reason[..199] + "…";
    }

    private static void Log(CrmDb db, JourneyEnrollment e, string outcome, string detail, DateTime now, Guid? outboundId = null) =>
        db.JourneyEvents.Add(new JourneyEvent
        {
            JourneyId = e.JourneyId, EnrollmentId = e.Id, ContactId = e.ContactId, Step = e.NextStep + 1, At = now,
            Outcome = outcome, Detail = detail.Length <= 300 ? detail : detail[..299] + "…", OutboundId = outboundId,
        });
}

/// Runs the engine every Journeys:PollSeconds (15 by default; 0 switches the worker off, as the tests do), so a new
/// lead's first message is queued within the minute. The outbox worker sends it.
public sealed class JourneyWorker(JourneyEngine engine, IConfiguration config, TimeProvider clock, ILogger<JourneyWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Journeys:PollSeconds", 15);
        if (seconds <= 0)
        {
            log.LogInformation("Journey worker is off (Journeys:PollSeconds = 0)");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, seconds)));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await engine.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Journey pass failed: {Reason}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
