using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record TexterView(bool Enabled, string TimeframeQuestion, string BudgetQuestion, string AreaQuestion,
    string DefaultTimeframe, string DefaultBudget, string DefaultArea, bool BotOn, int Asking, int QualifiedLast7Days,
    int HandedOverLast7Days, int TextsLast7Days);
public sealed record TexterBody(bool? Enabled, string? TimeframeQuestion, string? BudgetQuestion, string? AreaQuestion);
public sealed record LeadQualifyView(string? Status, string? Asking, string? Timeframe, string? Budget, string? Area,
    string? Reason, DateTime? At, bool Enabled);

/// Day 11: the AI texter's settings (managers change them), what it did in the last week, and what it learned
/// about one lead.
public static class TexterEndpoints
{
    public static void MapTexterEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/texter", Get);
        w.MapPut("/texter", Save);
        w.MapGet("/leads/{id:guid}/qualify", LeadQualify);
    }

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await ViewAsync(db, access, clock, ct));

    private static async Task<TexterView> ViewAsync(CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        var asking = await db.Leads.AsNoTracking().CountAsync(l => l.Qualify == QualifyStatus.Asking && l.Stage!.Kind == StageKind.Open, ct);
        var done = await db.Leads.AsNoTracking().Where(l => l.QualifyAt > since && l.Qualify != QualifyStatus.Asking)
            .GroupBy(l => l.Qualify).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var texts = await db.InboxMessages.AsNoTracking()
            .CountAsync(m => m.Direction == MessageDirection.Out && m.By == TexterRules.By && m.At > since, ct);
        return new TexterView(ws.TexterEnabled, ws.TexterTimeframeQuestion, ws.TexterBudgetQuestion, ws.TexterAreaQuestion,
            TexterRules.DefaultTimeframe, TexterRules.DefaultBudget, TexterRules.DefaultArea, ws.BotEnabled, asking,
            done.Where(d => d.Key == QualifyStatus.Qualified).Sum(d => d.Count),
            done.Where(d => d.Key == QualifyStatus.HandedOver).Sum(d => d.Count), texts);
    }

    private static async Task<IResult> Save(TexterBody req, CrmDb db, WorkspaceAccess access, TimeProvider clock, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the AI texter.");
        var problems = new Dictionary<string, string[]>();
        var timeframe = Question(req.TimeframeQuestion, "timeframeQuestion", problems);
        var budget = Question(req.BudgetQuestion, "budgetQuestion", problems);
        var area = Question(req.AreaQuestion, "areaQuestion", problems);
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        var ws = await db.Workspaces.SingleAsync(x => x.Id == access.WorkspaceId, ct);
        if (timeframe is not null) ws.TexterTimeframeQuestion = timeframe;
        if (budget is not null) ws.TexterBudgetQuestion = budget;
        if (area is not null) ws.TexterAreaQuestion = area;
        if (req.Enabled is { } on) ws.TexterEnabled = on;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Texter", ws.Slug, $"{access.AuditTag} enabled={ws.TexterEnabled}");
        return Results.Ok(await ViewAsync(db, access, clock, ct));
    }

    /// Empty means "use the default question". A question goes out word for word, so it may not carry a link,
    /// an email address, a phone number or a price.
    private static string? Question(string? value, string field, Dictionary<string, string[]> problems)
    {
        if (value is null) return null;
        var v = System.Text.RegularExpressions.Regex.Replace(value, @"\s+", " ").Trim();
        if (v.Length == 0) return "";
        if (v.Length > TexterRules.MaxQuestion) problems[field] = [$"Keep the question to {TexterRules.MaxQuestion} characters."];
        else if (Ai.ReplyGuard.Check(v, MessageChannel.Sms) is { } why)
            problems[field] = [why.Replace("The draft", "The question")];
        return v;
    }

    private static async Task<IResult> LeadQualify(Guid id, CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        var lead = await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return CrmResults.NotFound("Lead");
        var enabled = await db.Workspaces.AsNoTracking().Where(w => w.Id == access.WorkspaceId).Select(w => w.TexterEnabled).SingleAsync(ct);
        return Results.Ok(new LeadQualifyView(lead.Qualify?.ToString(), lead.QualifyAsking, lead.Timeframe, lead.Budget, lead.Area,
            lead.QualifyReason, lead.QualifyAt, enabled));
    }
}
