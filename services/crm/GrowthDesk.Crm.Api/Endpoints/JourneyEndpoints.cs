using GrowthDesk.Crm.Api.Automations;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Journeys;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record JourneyStepDto(int DelayMinutes, string Action, string Channel, string? Subject, string Body,
    string? WhatsAppTemplate, string? TemplateLanguage, string? TemplateParams);
public sealed record JourneyStats(int Active, int Completed, int Stopped, int Messages, int Blocked);
public sealed record JourneyDto(Guid Id, string Key, string Name, string Description, string Trigger, Guid? PipelineId,
    Guid? StageId, string? StageName, string? TagFilter, bool StopOnReply, bool StopOnStageChange, bool SkipImported, bool Active,
    DateTime ActiveSince, IReadOnlyList<JourneyStepDto> Steps, JourneyStats Stats,
    DateTime? PausedAt = null);   // Day 36: held on the War room page
public sealed record JourneyBody(string? Name, string? Description, string? Trigger, Guid? PipelineId, Guid? StageId,
    string? TagFilter, bool StopOnReply, bool StopOnStageChange, bool SkipImported, bool Active, List<JourneyStepDto>? Steps);
public sealed record ActiveBody(bool Active);
/// AlertsPlatform (Day 23): "n8n", "Zapier", "Make" or "the webhook" when team alerts are set up, else null.
public sealed record JourneySettings(string ReviewUrl, bool N8nReady, IReadOnlyDictionary<string, string> Placeholders,
    string? AlertsPlatform = null);
public sealed record JourneySettingsBody(string? ReviewUrl);
public sealed record JourneyEventRow(long Id, DateTime At, Guid JourneyId, string Journey, Guid ContactId, string ContactName,
    int Step, string Outcome, string Detail);
public sealed record EnrollmentRow(Guid Id, Guid JourneyId, string Journey, string Status, int NextStep, int Steps,
    DateTime? NextAt, DateTime StartedAt, DateTime? EndedAt, string? EndReason);

/// Day 9: journeys. Everyone in the workspace can read them; only a manager changes them, switches them on or off,
/// or runs a pass straight away. Switching one on (again) sets ActiveSince to now, so it never messages the backlog;
/// switching one off stops everyone in it at their next step.
public static class JourneyEndpoints
{
    public static void MapJourneyEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/journeys", List);
        w.MapGet("/journeys/settings", Settings);
        w.MapPut("/journeys/settings", SaveSettings);
        w.MapGet("/journeys/events", Events);
        w.MapPost("/journeys/run", Run);
        w.MapPost("/journeys", Create);
        w.MapPut("/journeys/{id:guid}", Update);
        w.MapPost("/journeys/{id:guid}/active", SetActive);
        w.MapGet("/contacts/{id:guid}/journeys", ForContact);
    }

    private static async Task<IResult> List(CrmDb db, TimeProvider clock, CancellationToken ct)
    {
        var journeys = await db.Journeys.AsNoTracking().Include(j => j.Steps).OrderBy(j => j.CreatedAt).ToListAsync(ct);
        return Results.Ok(await ToDtosAsync(db, journeys, clock.GetUtcNow().UtcDateTime, ct));
    }

    private static async Task<List<JourneyDto>> ToDtosAsync(CrmDb db, List<Journey> journeys, DateTime now, CancellationToken ct)
    {
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var counts = await db.JourneyEnrollments.AsNoTracking()
            .GroupBy(e => new { e.JourneyId, e.Status })
            .Select(g => new { g.Key.JourneyId, g.Key.Status, Count = g.Count() }).ToListAsync(ct);
        var since = now.AddDays(-30);
        var sent = await db.JourneyEvents.AsNoTracking().Where(e => e.At >= since && e.OutboundId != null)
            .GroupBy(e => new { e.JourneyId, Blocked = e.Outcome == "Blocked" })
            .Select(g => new { g.Key.JourneyId, g.Key.Blocked, Count = g.Count() }).ToListAsync(ct);
        int Count(Guid id, EnrollmentStatus s) => counts.Where(c => c.JourneyId == id && c.Status == s).Sum(c => c.Count);
        return journeys.Select(j => new JourneyDto(j.Id, j.Key, j.Name, j.Description, j.Trigger.ToString(), j.PipelineId, j.StageId,
            j.StageId is { } sid ? stages.GetValueOrDefault(sid) : null, j.TagFilter, j.StopOnReply, j.StopOnStageChange, j.SkipImported,
            j.Active, j.ActiveSince,
            j.Steps.OrderBy(s => s.Position).Select(s => new JourneyStepDto(s.DelayMinutes, s.Action.ToString(), s.Channel.ToString(),
                s.Subject, s.Body, s.WhatsAppTemplate, s.TemplateLanguage, s.TemplateParams)).ToList(),
            new JourneyStats(Count(j.Id, EnrollmentStatus.Active), Count(j.Id, EnrollmentStatus.Completed), Count(j.Id, EnrollmentStatus.Stopped),
                sent.Where(x => x.JourneyId == j.Id).Sum(x => x.Count), sent.Where(x => x.JourneyId == j.Id && x.Blocked).Sum(x => x.Count)), j.PausedAt))
            .ToList();
    }

    private static async Task<IResult> Settings(CrmDb db, WorkspaceAccess access, IConfiguration config, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var key = config["Journeys:N8nWebhookKey"];
        var url = config["Journeys:N8nWebhookUrl"];
        var ready = !string.IsNullOrWhiteSpace(url) && key is { Length: >= 16 };
        return Results.Ok(new JourneySettings(ws.ReviewUrl, ready, JourneyRules.Placeholders,
            ready ? AutomationRules.Say(AutomationRules.Platform(url)) : null));
    }

    private static async Task<IResult> SaveSettings(JourneySettingsBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        IConfiguration config, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change journeys.");
        var url = req.ReviewUrl?.Trim() ?? "";
        if (url.Length > 300 || (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)))
            return CrmResults.Invalid("reviewUrl", "Enter an https link of up to 300 characters, or leave it empty.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == access.WorkspaceId, ct);
        ws.ReviewUrl = url;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Workspace", ws.Id.ToString(), $"{access.AuditTag} review link");
        return await Settings(db, access, config, ct);
    }

    /// The latest journey activity in the workspace (or one journey's), newest first. A seat sees only its own contacts'.
    private static async Task<IResult> Events(CrmDb db, Guid? journeyId, CancellationToken ct)
    {
        var q = db.JourneyEvents.AsNoTracking();
        if (journeyId is { } jid) q = q.Where(e => e.JourneyId == jid);
        var rows = await q.OrderByDescending(e => e.Id).Take(200).ToListAsync(ct);
        var contactIds = rows.Select(r => r.ContactId).Distinct().ToList();
        var names = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => (c.FirstName + " " + c.LastName).Trim(), ct);
        var journeys = await db.Journeys.AsNoTracking().ToDictionaryAsync(j => j.Id, j => j.Name, ct);
        return Results.Ok(rows.Where(r => names.ContainsKey(r.ContactId)).Take(50)
            .Select(r => new JourneyEventRow(r.Id, r.At, r.JourneyId, journeys.GetValueOrDefault(r.JourneyId, "(removed)"), r.ContactId,
                names[r.ContactId], r.Step, r.Outcome, r.Detail)).ToList());
    }

    /// Runs one pass for this workspace now, instead of waiting for the worker (handy in a demo).
    private static async Task<IResult> Run(WorkspaceAccess access, JourneyEngine engine, IAuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can run journeys by hand.");
        var result = await engine.RunOnceAsync(clock.GetUtcNow().UtcDateTime, ct, access.WorkspaceId);
        await audit.WriteAsync("Run", "Journeys", access.Slug,
            $"{access.AuditTag} enrolled {result.Enrolled}, steps {result.StepsRun}, stopped {result.Stopped}");
        return Results.Ok(result);
    }

    private static async Task<IResult> Create(JourneyBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change journeys.");
        if (await ValidateAsync(db, req, ct) is { } problem) return problem;
        var now = clock.GetUtcNow().UtcDateTime;
        var j = new Journey { CreatedAt = now, ActiveSince = now };
        Apply(j, req, now);
        db.Journeys.Add(j);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Journey", j.Id.ToString(), $"{access.AuditTag} {j.Name} ({j.Trigger}, {j.Steps.Count} steps)");
        return Results.Created($"/api/crm/w/{access.Slug}/journeys/{j.Id}", (await ToDtosAsync(db, [j], now, ct))[0]);
    }

    private static async Task<IResult> Update(Guid id, JourneyBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change journeys.");
        var j = await db.Journeys.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return CrmResults.NotFound("Journey");
        if (await ValidateAsync(db, req, ct) is { } problem) return problem;
        var now = clock.GetUtcNow().UtcDateTime;
        db.JourneySteps.RemoveRange(j.Steps);
        j.Steps.Clear();
        Apply(j, req, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Journey", j.Id.ToString(), $"{access.AuditTag} {j.Name} ({j.Trigger}, {j.Steps.Count} steps)");
        return Results.Ok((await ToDtosAsync(db, [j], now, ct))[0]);
    }

    private static async Task<IResult> SetActive(Guid id, ActiveBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can switch journeys on or off.");
        var j = await db.Journeys.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return CrmResults.NotFound("Journey");
        var now = clock.GetUtcNow().UtcDateTime;
        if (req.Active && !j.Active) j.ActiveSince = now;
        j.Active = req.Active;
        j.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(req.Active ? "Activate" : "Deactivate", "Journey", j.Id.ToString(), $"{access.AuditTag} {j.Name}");
        return Results.Ok((await ToDtosAsync(db, [j], now, ct))[0]);
    }

    private static async Task<IResult> ForContact(Guid id, CrmDb db, CancellationToken ct)
    {
        if (!await db.Contacts.AnyAsync(c => c.Id == id, ct)) return CrmResults.NotFound("Contact");
        var names = await db.Journeys.AsNoTracking().Select(j => new { j.Id, j.Name, Steps = j.Steps.Count }).ToDictionaryAsync(j => j.Id, ct);
        var rows = await db.JourneyEnrollments.AsNoTracking().Where(e => e.ContactId == id)
            .OrderByDescending(e => e.StartedAt).Take(20).ToListAsync(ct);
        return Results.Ok(rows.Select(e => new EnrollmentRow(e.Id, e.JourneyId, names.TryGetValue(e.JourneyId, out var j) ? j.Name : "(removed)",
            e.Status.ToString(), e.NextStep, j?.Steps ?? 0, e.Status == EnrollmentStatus.Active ? e.NextAt : null, e.StartedAt, e.EndedAt,
            e.EndReason)).ToList());
    }

    private static async Task<IResult?> ValidateAsync(CrmDb db, JourneyBody req, CancellationToken ct)
    {
        var p = new Dictionary<string, string[]>();
        var name = req.Name?.Trim() ?? "";
        if (name.Length is < 1 or > 80) p["name"] = ["Enter a name of up to 80 characters."];
        if ((req.Description?.Trim().Length ?? 0) > 300) p["description"] = ["Use up to 300 characters."];
        if (!Enum.TryParse<JourneyTrigger>(req.Trigger, true, out var trigger) || !Enum.IsDefined(trigger))
            p["trigger"] = ["Choose LeadCreated, StageEntered or Birthday."];
        else if (trigger == JourneyTrigger.StageEntered && (req.StageId is not { } sid || !await db.Stages.AnyAsync(s => s.Id == sid, ct)))
            p["stageId"] = ["Choose the stage that starts this journey."];
        else if (trigger == JourneyTrigger.LeadCreated && req.PipelineId is { } pid && !await db.Pipelines.AnyAsync(x => x.Id == pid, ct))
            p["pipelineId"] = ["Choose a pipeline of this workspace, or any pipeline."];
        if ((req.TagFilter?.Trim().Length ?? 0) > 60) p["tagFilter"] = ["Use one tag of up to 60 characters."];

        var steps = req.Steps ?? [];
        if (steps.Count is < 1 or > JourneyRules.MaxSteps) p["steps"] = [$"Give from 1 to {JourneyRules.MaxSteps} steps."];
        for (var i = 0; i < Math.Min(steps.Count, JourneyRules.MaxSteps); i++)
        {
            var s = steps[i];
            if (!Enum.TryParse<JourneyAction>(s.Action, true, out var action) || !Enum.IsDefined(action))
            {
                p[$"steps[{i}].action"] = ["Choose Message or NotifyTeam."];
                continue;
            }
            if (!Enum.TryParse<JourneyChannel>(s.Channel, true, out var channel) || !Enum.IsDefined(channel))
            {
                p[$"steps[{i}].channel"] = ["Choose Best, Email, Sms or WhatsApp."];
                continue;
            }
            foreach (var (k, v) in JourneyRules.CheckStep(i, action, channel, s.DelayMinutes, s.Subject, s.Body, s.WhatsAppTemplate,
                         s.TemplateLanguage, s.TemplateParams))
                p[k] = v;
        }
        return p.Count > 0 ? Results.ValidationProblem(p) : null;
    }

    private static void Apply(Journey j, JourneyBody req, DateTime now)
    {
        var trigger = Enum.Parse<JourneyTrigger>(req.Trigger!, true);
        if (req.Active && !j.Active) j.ActiveSince = now;
        j.Name = req.Name!.Trim();
        j.Description = req.Description?.Trim() ?? "";
        j.Trigger = trigger;
        j.PipelineId = trigger == JourneyTrigger.LeadCreated ? req.PipelineId : null;
        j.StageId = trigger == JourneyTrigger.StageEntered ? req.StageId : null;
        j.TagFilter = string.IsNullOrWhiteSpace(req.TagFilter) ? null : req.TagFilter.Trim().ToLowerInvariant();
        j.StopOnReply = req.StopOnReply;
        j.StopOnStageChange = req.StopOnStageChange;
        j.SkipImported = req.SkipImported;
        j.Active = req.Active;
        j.UpdatedAt = now;
        var steps = req.Steps!;
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            var action = Enum.Parse<JourneyAction>(s.Action, true);
            var template = action == JourneyAction.Message && !string.IsNullOrWhiteSpace(s.WhatsAppTemplate) ? s.WhatsAppTemplate.Trim() : null;
            j.Steps.Add(new JourneyStep
            {
                JourneyId = j.Id, Position = i, DelayMinutes = s.DelayMinutes, Action = action,
                Channel = Enum.Parse<JourneyChannel>(s.Channel, true),
                Subject = string.IsNullOrWhiteSpace(s.Subject) ? null : s.Subject.Trim(), Body = s.Body.Trim(),
                WhatsAppTemplate = template, TemplateLanguage = template is null ? null : s.TemplateLanguage?.Trim(),
                TemplateParams = template is null || string.IsNullOrWhiteSpace(s.TemplateParams) ? null
                    : string.Join(",", JourneyRules.SplitNames(s.TemplateParams)),
            });
        }
    }
}
