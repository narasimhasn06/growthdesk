using System.Security.Claims;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Day 21: AI discount suggestions. Members read; managers find, approve and reject.
public static class DiscountEndpoints
{
    public static void MapDiscountEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/commerce/suggestions", (DiscountService s, CancellationToken ct) => Run(async () => Results.Ok(await s.ListAsync(ct))));
        w.MapPost("/commerce/suggestions/find", (DiscountService s, WorkspaceAccess a, CancellationToken ct) =>
            Manage(a, "look for discount suggestions", async () => Results.Ok(await s.FindAsync(ct))));
        w.MapPost("/commerce/suggestions/samples",
            (DiscountService s, CommerceInbox inbox, CommerceProcessor processor, WorkspaceAccess a, CancellationToken ct) =>
                Manage(a, "add sample suggestions", async () => Results.Ok(await s.SamplesAsync(inbox, processor, ct))));
        w.MapPost("/commerce/suggestions/{id:guid}/approve",
            (Guid id, DiscountApproveBody req, DiscountService s, WorkspaceAccess a, HttpContext http, CancellationToken ct) =>
                Manage(a, "approve discounts", async () => Results.Ok(await s.ApproveAsync(id, req, Who(http.User), ct))));
        w.MapPost("/commerce/suggestions/{id:guid}/reject",
            (Guid id, DiscountRejectBody req, DiscountService s, WorkspaceAccess a, HttpContext http, CancellationToken ct) =>
                Manage(a, "reject discounts", async () => Results.Ok(await s.RejectAsync(id, req.Note, Who(http.User), ct))));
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
