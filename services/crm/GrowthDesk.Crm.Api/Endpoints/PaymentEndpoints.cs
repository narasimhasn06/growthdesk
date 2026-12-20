using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Payments;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Day 22: payments and access. Public: POST /api/hooks/razorpay/{ws}, checked with the workspace's Razorpay webhook secret
/// (Razorpay:Accounts:{ws}:WebhookSecret), stored once per x-razorpay-event-id in the commerce queue and answered at once;
/// the worker applies it (PaymentHandler). The team: offers, payment links, access grants. Members read; managers change.
public static class PaymentEndpoints
{
    private const int MaxBody = 1024 * 1024;

    public static void MapRazorpayHooks(this WebApplication app) =>
        app.MapPost($"{PaymentRules.HookPrefix}/{{ws}}", Receive).AllowAnonymous();

    public static void MapPaymentEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/payments", (PaymentService s, CancellationToken ct) => Run(async () => Results.Ok(await s.OverviewAsync(ct))));
        w.MapPost("/payments/offers", (OfferBody body, PaymentService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "add offers", async () => Results.Ok(await s.SaveOfferAsync(null, body, ct))));
        w.MapPut("/payments/offers/{id:guid}", (Guid id, OfferBody body, PaymentService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "change offers", async () => Results.Ok(await s.SaveOfferAsync(id, body, ct))));
        w.MapPost("/payments/links", (LinkBody body, PaymentService s, WorkspaceAccess a, HttpContext http, CancellationToken ct) =>
            Manage(a, "send payment links", async () => Results.Ok(await s.CreateLinkAsync(body, Who(http.User), ct))));
        w.MapPost("/payments/grants/{id:guid}/revoke", (Guid id, RevokeBody body, PaymentService s, WorkspaceAccess a, HttpContext http, CancellationToken ct) =>
            Manage(a, "revoke access", async () => Results.Ok(await s.RevokeAsync(id, body.Reason, Who(http.User), ct))));
        w.MapPost("/payments/grants/{id:guid}/sync", (Guid id, PaymentService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "sync access", async () => Results.Ok(await s.RetrySyncAsync(id, ct))));
        w.MapPost("/payments/samples",
            (PaymentSampleBody body, PaymentService s, CommerceInbox inbox, CommerceProcessor processor, WorkspaceAccess a, CancellationToken ct) =>
                Manage(a, "add sample payments", async () => Results.Ok(await s.SamplesAsync(body.Kind, inbox, processor, ct))));
    }

    private static async Task<IResult> Receive(string ws, HttpRequest request, CrmDb db, WorkspaceAccess access, CommerceInbox inbox,
        IConfiguration config, ILogger<PaymentService> log, CancellationToken ct)
    {
        var slug = ws.ToLowerInvariant();
        var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == slug, ct);
        if (workspace is null) return Results.Problem("Workspace not found.", statusCode: StatusCodes.Status404NotFound);
        var secret = config[PaymentRules.WebhookSecretKey(slug)];
        if (string.IsNullOrEmpty(secret))
            return Results.Problem("This workspace has no Razorpay webhook secret set.", statusCode: StatusCodes.Status401Unauthorized);
        if (request.ContentLength is > MaxBody) return Results.Problem("Too large.", statusCode: StatusCodes.Status413PayloadTooLarge);

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBody) return Results.Problem("Too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
            buffer.Write(chunk, 0, read);
        }
        var body = buffer.ToArray();
        if (!PaymentRules.SignatureValid(request.Headers[PaymentRules.SignatureHeader].FirstOrDefault(), body, secret))
        {
            log.LogWarning("Razorpay webhook for {Workspace} refused: the signature didn't match", slug);
            return Results.Problem("The webhook signature didn't match.", statusCode: StatusCodes.Status401Unauthorized);
        }
        var eventId = request.Headers[PaymentRules.EventIdHeader].FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(eventId)) return Results.Problem("The x-razorpay-event-id header is missing.", statusCode: StatusCodes.Status400BadRequest);

        var text = Encoding.UTF8.GetString(body);
        string? name, account = null, payId = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            name = root.TryGetProperty("event", out var e) ? e.GetString() : null;
            if (root.TryGetProperty("account_id", out var acc)) account = acc.GetString();
            var parsed = name is null ? null : PaymentRules.Parse(text);
            payId = parsed?.Payment?.Id ?? parsed?.Refund?.PaymentId;
        }
        catch (JsonException) { return Results.Problem("Not a Razorpay event.", statusCode: StatusCodes.Status400BadRequest); }
        catch (InvalidOperationException) { return Results.Problem("Not a Razorpay event.", statusCode: StatusCodes.Status400BadRequest); }
        if (string.IsNullOrEmpty(name)) return Results.Problem("The event has no name.", statusCode: StatusCodes.Status400BadRequest);

        access.Set(workspace, null, MemberRole.Manager);
        var result = await inbox.ReceiveAsync(new CommerceDelivery(eventId, payId, name, account ?? "razorpay", PaymentRules.CreatedAt(text), false, text,
            Source: PaymentRules.Razorpay), ct);
        return Results.Ok(result);
    }

    private static string Who(ClaimsPrincipal user) => user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "the team";

    private static Task<IResult> Manage(WorkspaceAccess access, string what, Func<Task<IResult>> work) =>
        access.CanManage ? Run(work) : Task.FromResult(CrmResults.Forbidden($"Only a workspace manager can {what}."));

    private static async Task<IResult> Run(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (LotProblem p) when (p.Status == 400) { return CrmResults.Invalid(p.Field ?? "request", p.Message); }
        catch (LotProblem p) { return Results.Problem(p.Message, statusCode: p.Status); }
    }
}
