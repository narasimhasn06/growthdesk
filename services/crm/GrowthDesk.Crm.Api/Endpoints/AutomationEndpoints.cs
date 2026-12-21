using GrowthDesk.Crm.Api.Automations;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Endpoints;

/// Day 23: the automation flows (n8n, Zapier, Make) for a workspace, and a test send for the outgoing ones.
public static class AutomationEndpoints
{
    public static void MapAutomationEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/automations", (AutomationService s, CancellationToken ct) => Run(async () => Results.Ok(await s.OverviewAsync(ct))));
        w.MapPost("/automations/test", (AutomationTestBody body, AutomationService s, WorkspaceAccess a, CancellationToken ct) =>
            a.CanManage ? Run(async () => Results.Ok(await s.TestAsync(body, ct)))
                : Task.FromResult(CrmResults.Forbidden("Only a workspace manager can send a test.")));
    }

    private static async Task<IResult> Run(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (LotProblem p) when (p.Status == 400) { return CrmResults.Invalid(p.Field ?? "request", p.Message); }
        catch (LotProblem p) { return Results.Problem(p.Message, statusCode: p.Status); }
    }
}
