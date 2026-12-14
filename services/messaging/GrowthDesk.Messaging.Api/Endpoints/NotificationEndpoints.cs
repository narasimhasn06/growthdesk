using System.Security.Claims;
using GrowthDesk.Messaging.Api.Alerts;
using GrowthDesk.Messaging.Api.Data;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Messaging.Api.Endpoints;

public sealed record SettingsDto(bool Enabled, bool ErrorAlerts, int ThrottleMinutes, bool QueueAlerts, int QueueMaxItems, int QueueMaxHours);
public sealed record NewRecipient(string? Email);
public sealed record RecipientEnabled(bool Enabled);

public static class NotificationEndpoints
{
    private const int MaxRecipients = 20;

    public static void MapNotificationEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/notifications").RequireAuthorization(Policies.Admin);
        g.MapGet("/settings", GetSettings);
        g.MapPut("/settings", PutSettings);
        g.MapGet("/recipients", ListRecipients);
        g.MapPost("/recipients", AddRecipient);
        g.MapPut("/recipients/{id:int}", SetRecipient);
        g.MapDelete("/recipients/{id:int}", RemoveRecipient);
        g.MapPost("/test-email", SendTest);
        g.MapGet("/history", History);
    }

    private static SettingsDto ToDto(AlertSettings s) =>
        new(s.Enabled, s.ErrorAlerts, s.ThrottleMinutes, s.QueueAlerts, s.QueueMaxItems, s.QueueMaxHours);

    private static RecipientDto ToDto(AlertRecipient r) => new(r.Id, r.Email, r.Enabled, r.AddedBy, r.AddedAt);

    private static async Task<IResult> GetSettings(MessagingDb db, CancellationToken ct) =>
        Results.Ok(ToDto(await db.Settings.AsNoTracking().SingleAsync(ct)));

    private static async Task<IResult> PutSettings(SettingsDto req, MessagingDb db, IAuditLog audit, CancellationToken ct)
    {
        var problems = new Dictionary<string, string[]>();
        if (req.ThrottleMinutes is < 1 or > 1440) problems["throttleMinutes"] = ["Use 1 to 1440 minutes."];
        if (req.QueueMaxItems is < 0 or > 1000) problems["queueMaxItems"] = ["Use 0 to 1000 items."];
        if (req.QueueMaxHours is < 1 or > 720) problems["queueMaxHours"] = ["Use 1 to 720 hours."];
        if (problems.Count > 0) return Results.ValidationProblem(problems);

        var s = await db.Settings.SingleAsync(ct);
        s.Enabled = req.Enabled;
        s.ErrorAlerts = req.ErrorAlerts;
        s.ThrottleMinutes = req.ThrottleMinutes;
        s.QueueAlerts = req.QueueAlerts;
        s.QueueMaxItems = req.QueueMaxItems;
        s.QueueMaxHours = req.QueueMaxHours;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("SettingsChange", "AlertSettings", "1",
            $"enabled={s.Enabled}, errors={s.ErrorAlerts}, queue={s.QueueAlerts}");
        return Results.Ok(ToDto(s));
    }

    private static async Task<IResult> ListRecipients(MessagingDb db, CancellationToken ct) =>
        Results.Ok(await db.Recipients.AsNoTracking().OrderBy(r => r.Email)
            .Select(r => new RecipientDto(r.Id, r.Email, r.Enabled, r.AddedBy, r.AddedAt)).ToListAsync(ct));

    private static async Task<IResult> AddRecipient(NewRecipient req, MessagingDb db, IAuditLog audit,
        ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        var email = req.Email?.Trim().ToLowerInvariant();
        if (email is null || !AlertRules.IsValidEmail(email))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Enter a valid email address."] });
        if (await db.Recipients.AnyAsync(r => r.Email == email, ct))
            return Results.Problem("That address is already on the list.", statusCode: StatusCodes.Status409Conflict);
        if (await db.Recipients.CountAsync(ct) >= MaxRecipients)
            return Results.Problem($"The list is limited to {MaxRecipients} addresses.", statusCode: StatusCodes.Status400BadRequest);

        var r = new AlertRecipient
        {
            Email = email,
            AddedBy = user.FindFirstValue("email") ?? "unknown",
            AddedAt = clock.GetUtcNow().UtcDateTime
        };
        db.Recipients.Add(r);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "AlertRecipient", r.Id.ToString(), email);
        return Results.Created($"/api/notifications/recipients/{r.Id}", ToDto(r));
    }

    private static async Task<IResult> SetRecipient(int id, RecipientEnabled req, MessagingDb db, IAuditLog audit, CancellationToken ct)
    {
        var r = await db.Recipients.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return Results.NotFound();
        r.Enabled = req.Enabled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "AlertRecipient", id.ToString(), req.Enabled ? "resumed" : "paused");
        return Results.Ok(ToDto(r));
    }

    private static async Task<IResult> RemoveRecipient(int id, MessagingDb db, IAuditLog audit, CancellationToken ct)
    {
        var r = await db.Recipients.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return Results.NotFound();
        db.Recipients.Remove(r);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Delete", "AlertRecipient", id.ToString(), r.Email);
        return Results.Ok(new { id });
    }

    private static async Task<IResult> SendTest(MessagingDb db, MailSender mail, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var to = await db.Recipients.AsNoTracking().Where(r => r.Enabled).Select(r => r.Email).ToListAsync(ct);
        if (to.Count == 0)
            return Results.Problem("Add at least one recipient (and don't pause it) first.", statusCode: StatusCodes.Status400BadRequest);

        const string subject = "[GrowthDesk] Test alert email";
        string? failure = null;
        try { await mail.SendAsync(to, subject, "This is a test from GrowthDesk. If you can read it, alert emails reach you.", ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { failure = ex.Message; }

        db.History.Add(new AlertHistory
        {
            At = clock.GetUtcNow().UtcDateTime, Kind = "Test", Key = "Test", Subject = subject,
            Recipients = to.Count, Result = failure is null ? "Sent" : "Failed"
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("TestEmail", "AlertSettings", "1", $"{to.Count} recipients");
        return failure is null
            ? Results.Ok(new { sentTo = to.Count })
            : Results.Problem($"The mail server didn't accept the message: {failure}", statusCode: StatusCodes.Status502BadGateway);
    }

    private static async Task<IResult> History(MessagingDb db, CancellationToken ct) =>
        Results.Ok(await db.History.AsNoTracking().OrderByDescending(h => h.Id).Take(30)
            .Select(h => new { h.Id, h.At, h.Kind, h.Subject, h.Recipients, h.Result }).ToListAsync(ct));
}