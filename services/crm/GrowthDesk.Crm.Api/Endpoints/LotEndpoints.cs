using System.Security.Claims;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record RecallBody(string? Reason);
public sealed record NotifyBody(string? Channel, string? Subject, string? Message);

/// Day 19: supplier lots, the trace from a lot to orders and customers, and the recall.
public static class LotEndpoints
{
    public static void MapLotEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/commerce/lots", List);
        w.MapGet("/commerce/lots/{id:guid}", Detail);
        w.MapPost("/commerce/lots", Receive);
        w.MapPost("/commerce/lots/samples", Samples);
        w.MapPost("/commerce/lots/{id:guid}/recall", Recall);
        w.MapPost("/commerce/lots/{id:guid}/notify", Notify);
    }

    private static async Task<IResult> List(Guid? variantId, LotService lots, CancellationToken ct) =>
        Results.Ok(await lots.ListAsync(variantId, ct));

    private static Task<IResult> Detail(Guid id, LotService lots, CancellationToken ct) =>
        Run(async () => Results.Ok(await lots.DetailAsync(id, ct)));

    private static Task<IResult> Receive(ReceiveLot req, LotService lots, WorkspaceAccess access, CancellationToken ct) =>
        !access.CanManage
            ? Task.FromResult(CrmResults.Forbidden("Only a workspace manager can receive lots."))
            : Run(async () => Results.Ok(await lots.ReceiveAsync(req, ct)));

    private static Task<IResult> Samples(LotService lots, WorkspaceAccess access, CancellationToken ct) =>
        !access.CanManage
            ? Task.FromResult(CrmResults.Forbidden("Only a workspace manager can add sample lots."))
            : Run(async () => Results.Ok(new { Added = await lots.SamplesAsync(ct) }));

    private static Task<IResult> Recall(Guid id, RecallBody req, LotService lots, WorkspaceAccess access, HttpContext http,
        CancellationToken ct) =>
        !access.CanManage
            ? Task.FromResult(CrmResults.Forbidden("Only a workspace manager can recall a lot."))
            : Run(async () => Results.Ok(await lots.RecallAsync(id, req.Reason, Who(http), ct)));

    private static Task<IResult> Notify(Guid id, NotifyBody req, LotService lots, WorkspaceAccess access, HttpContext http,
        CancellationToken ct) =>
        !access.CanManage
            ? Task.FromResult(CrmResults.Forbidden("Only a workspace manager can message a recall's customers."))
            : Run(async () => Results.Ok(await lots.NotifyAsync(id, req.Channel, req.Subject, req.Message, Who(http), ct)));

    private static string Who(HttpContext http) =>
        http.User.FindFirstValue("name") ?? http.User.FindFirstValue("email") ?? "the team";

    private static async Task<IResult> Run(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (LotProblem p) when (p.Status == 400) { return CrmResults.Invalid(p.Field ?? "lot", p.Message); }
        catch (LotProblem p) { return Results.Problem(p.Message, statusCode: p.Status); }
    }
}
