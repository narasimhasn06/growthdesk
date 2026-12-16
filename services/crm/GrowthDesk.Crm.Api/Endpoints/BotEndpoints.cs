using GrowthDesk.Crm.Api.Bot;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record BotView(bool Enabled, string RegistrationUrl, string RenewalUrl, string Pricing, string PricingAr,
    string MenuEn, string MenuAr, int RepliesLast7Days, int InMenu, int HandedToStaff);
public sealed record BotBody(bool? Enabled, string? RegistrationUrl, string? RenewalUrl, string? Pricing, string? PricingAr);

/// Day 10: the WhatsApp and Telegram menu bot. Its settings (managers change them), what it did in the last week,
/// and "hand back to the bot" for a thread a person had taken.
public static class BotEndpoints
{
    public static void MapBotEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/bot", Get);
        w.MapPut("/bot", Save);
        w.MapPost("/inbox/conversations/{id:guid}/bot", Resume);
    }

    private static async Task<IResult> Get(CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await ViewAsync(db, access, clock, ct));

    private static async Task<BotView> ViewAsync(CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        var replies = await db.InboxMessages.AsNoTracking()
            .CountAsync(m => m.Direction == MessageDirection.Out && m.By == BotScript.By && m.At > since, ct);
        var inMenu = await db.Conversations.AsNoTracking()
            .CountAsync(c => c.Status == ConversationStatus.Open && c.BotStage == BotStage.Menu, ct);
        var staff = await db.Conversations.AsNoTracking()
            .CountAsync(c => c.Status == ConversationStatus.Open && c.BotStage == BotStage.Staff && c.NeedsHuman, ct);
        return new BotView(ws.BotEnabled, ws.BotRegistrationUrl, ws.BotRenewalUrl, ws.BotPricing, ws.BotPricingAr,
            BotScript.Menu("en"), BotScript.Menu("ar"), replies, inMenu, staff);
    }

    private static async Task<IResult> Save(BotBody req, CrmDb db, WorkspaceAccess access, TimeProvider clock, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change the bot.");
        var problems = new Dictionary<string, string[]>();
        var registration = Url(req.RegistrationUrl, "registrationUrl", problems);
        var renewal = Url(req.RenewalUrl, "renewalUrl", problems);
        var pricing = req.Pricing?.Trim();
        var pricingAr = req.PricingAr?.Trim();
        if (pricing is { Length: > 600 }) problems["pricing"] = ["Keep the price list to 600 characters."];
        if (pricingAr is { Length: > 600 }) problems["pricingAr"] = ["Keep the price list to 600 characters."];
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        var ws = await db.Workspaces.SingleAsync(x => x.Id == access.WorkspaceId, ct);
        if (registration is not null) ws.BotRegistrationUrl = registration;
        if (renewal is not null) ws.BotRenewalUrl = renewal;
        if (pricing is not null) ws.BotPricing = pricing;
        if (pricingAr is not null) ws.BotPricingAr = pricingAr;
        if (req.Enabled is { } on) ws.BotEnabled = on;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Bot", ws.Slug, $"{access.AuditTag} enabled={ws.BotEnabled}");
        return Results.Ok(await ViewAsync(db, access, clock, ct));
    }

    /// An empty string clears the link; anything else must be an http(s) address.
    private static string? Url(string? value, string field, Dictionary<string, string[]> problems)
    {
        if (value is null) return null;
        var v = value.Trim();
        if (v.Length == 0) return "";
        if (v.Length > 300 || !Uri.TryCreate(v, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http"))
            problems[field] = ["Enter a full link starting with https://, up to 300 characters."];
        return v;
    }

    /// A person had the thread (they replied, or the bot handed it over); the bot takes it back from the next message.
    /// Day 11: so does the AI texter, for the lead it was qualifying.
    private static async Task<IResult> Resume(Guid id, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var conversation = await db.Conversations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (conversation is null) return CrmResults.NotFound("Conversation");
        if (conversation.BotStage == BotStage.Staff && conversation.NeedsHuman) conversation.NeedsHuman = false;
        if (conversation.BotStage == BotStage.Staff) conversation.HumanReason = null;
        conversation.BotStage = null;
        conversation.BotMisses = 0;
        // Day 11: the AI texter carries on with the lead it handed over (or a person took), from the next reply
        var handed = await db.Leads.Where(l => l.ContactId == conversation.ContactId && l.Qualify == QualifyStatus.HandedOver
                && l.Stage!.Kind == StageKind.Open)
            .OrderByDescending(l => l.CreatedAt).FirstOrDefaultAsync(ct);
        if (handed is not null)
        {
            handed.Qualify = QualifyStatus.Asking;
            handed.QualifyMisses = 0;
            handed.QualifyReason = null;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Resume", "Bot", id.ToString(), access.AuditTag);
        return Results.NoContent();
    }
}
