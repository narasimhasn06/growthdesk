using System.Security.Claims;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record PayBody(IReadOnlyList<Guid>? Ids);
public sealed record RemindBody(string? Channel, string? Message);

/// Day 20: reps and commissions, wholesale accounts and reorders. Members read; managers change.
public static class WholesaleEndpoints
{
    public static void MapWholesaleEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/commerce/reps", (WholesaleService s, CancellationToken ct) => Run(async () => Results.Ok(await s.RepsAsync(ct))));
        w.MapPost("/commerce/reps", (RepBody req, WholesaleService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "add a rep", async () => Results.Ok(await s.SaveRepAsync(null, req, ct))));
        w.MapPut("/commerce/reps/{id:guid}", (Guid id, RepBody req, WholesaleService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "change a rep", async () => Results.Ok(await s.SaveRepAsync(id, req, ct))));
        w.MapGet("/commerce/commissions", (Guid? repId, string? status, WholesaleService s, CancellationToken ct) =>
            Run(async () => Results.Ok(await s.CommissionsAsync(repId, status, ct))));
        w.MapPost("/commerce/commissions/pay", (PayBody req, WholesaleService s, WorkspaceAccess a, HttpContext http, CancellationToken ct) =>
            Manage(a, "mark commissions paid", async () =>
            {
                var (paid, skipped) = await s.PayAsync(req.Ids ?? [], Who(http.User), ct);
                return Results.Ok(new { Paid = paid, Skipped = skipped });
            }));

        w.MapGet("/commerce/wholesale", (WholesaleService s, CancellationToken ct) => Run(async () => Results.Ok(await s.AccountsAsync(ct))));
        w.MapGet("/commerce/wholesale/candidates", (WholesaleService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "add a wholesale account", async () => Results.Ok(await s.CandidatesAsync(ct))));
        w.MapPost("/commerce/wholesale", (AccountBody req, WholesaleService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "add a wholesale account", async () => Results.Ok(await s.SaveAccountAsync(null, req, ct))));
        w.MapPut("/commerce/wholesale/{id:guid}", (Guid id, AccountBody req, WholesaleService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "change a wholesale account", async () => Results.Ok(await s.SaveAccountAsync(id, req, ct))));
        w.MapPost("/commerce/wholesale/check", (WholesaleService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "send reorder alerts", async () => Results.Ok(await s.CheckAsync(ct))));
        w.MapPost("/commerce/wholesale/{id:guid}/remind",
            (Guid id, RemindBody req, WholesaleService s, WorkspaceAccess a, HttpContext http, CancellationToken ct) =>
                Manage(a, "send reorder reminders", async () => Results.Ok(await s.RemindAsync(id, req.Channel, req.Message, Who(http.User), ct))));
        w.MapPost("/commerce/wholesale/samples",
            (WholesaleService s, CommerceInbox inbox, CommerceProcessor processor, WorkspaceAccess a, CancellationToken ct) =>
                Manage(a, "add sample wholesale data", async () => Results.Ok(await s.SamplesAsync(inbox, processor, ct))));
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
