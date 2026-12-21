using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Journeys;
using GrowthDesk.Crm.Api.Payments;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Automations;

public sealed record AutomationFlow(string Key, string Name, string Direction, string What, string? Platform, string? Target,
    bool Ready, string Setting);
public sealed record AutomationSource(Guid Id, string Name, string Kind, string KeyPrefix, bool Active, DateTime? LastReceivedAt,
    int ReceivedCount);
public sealed record AutomationsOverview(string HookUrl, string KeyHeader, IReadOnlyList<AutomationFlow> Flows,
    IReadOnlyList<AutomationSource> Sources);
public sealed record AutomationTestBody(string? Flow);
public sealed record AutomationTestResult(string Flow, string? Platform, string Outcome, string Detail);

/// Day 23: the three flows that leave or enter GrowthDesk through an automation platform, whichever one runs them (n8n,
/// Zapier or Make): leads coming in, journey "tell the team" steps going out, and access grants and revokes going out.
/// GrowthDesk only speaks plain signed HTTP, so moving a flow between platforms is a URL change, not a code change.
public sealed class AutomationService(CrmDb db, WorkspaceAccess access, IConfiguration config, IJourneyNotifier notifier,
    IAccessProvider provider, IAuditLog audit, TimeProvider clock)
{
    private async Task<Workspace> Ws(CancellationToken ct) => await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);

    public async Task<AutomationsOverview> OverviewAsync(CancellationToken ct)
    {
        var ws = await Ws(ct);
        var journeyUrl = config["Journeys:N8nWebhookUrl"];
        var journeyReady = AutomationRules.Platform(journeyUrl) is not null && config["Journeys:N8nWebhookKey"] is { Length: >= 16 };
        var accessUrl = config[WebhookAccessProvider.UrlKey(ws.Slug)];
        var flows = new List<AutomationFlow>
        {
            new("intake", "Leads in", "in", "A form, ad or sheet row becomes a contact and a lead: the platform POSTs it to the hook URL " +
                "below with an API source's key.", null, null, true, "An API source on the Intake page"),
            new(AutomationRules.Journey, "Journey alerts out", "out", "A journey's \"tell the team\" step is POSTed with the key in " +
                "X-GrowthDesk-Key; the platform emails or messages the owner.", AutomationRules.Platform(journeyUrl),
                AutomationRules.Mask(journeyUrl), journeyReady, "N8N_JOURNEY_WEBHOOK_URL and N8N_JOURNEY_WEBHOOK_KEY"),
            new(AutomationRules.Access, "Access changes out", "out", "Each access grant and revoke is POSTed as JSON, signed in " +
                "X-GrowthDesk-Signature; the platform adds or removes the member on the course or community site.",
                AutomationRules.Platform(accessUrl), AutomationRules.Mask(accessUrl), AutomationRules.Platform(accessUrl) is not null,
                $"Access__Workspaces__{ws.Slug}__WebhookUrl (and WebhookSecret)"),
        };
        var sources = await db.IntakeSources.AsNoTracking().Where(s => s.Kind == IntakeKind.Api)
            .OrderByDescending(s => s.Active).ThenByDescending(s => s.LastReceivedAt).ThenBy(s => s.Name)
            .Select(s => new AutomationSource(s.Id, s.Name, s.Kind.ToString(), s.KeyPrefix, s.Active, s.LastReceivedAt, s.ReceivedCount))
            .ToListAsync(ct);
        var baseUrl = (config["Commerce:PublicBaseUrl"] ?? "").TrimEnd('/');
        return new AutomationsOverview($"{baseUrl}/api/hooks/{ws.Slug}", IntakeEndpoints.KeyHeader, flows, sources);
    }

    /// Sends one test to the platform behind a flow, marked as a test, so a manager sees it arrive in Zapier, Make or n8n.
    public async Task<AutomationTestResult> TestAsync(AutomationTestBody body, CancellationToken ct)
    {
        var ws = await Ws(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        AutomationTestResult result;
        switch (body.Flow?.Trim().ToLowerInvariant())
        {
            case AutomationRules.Journey:
            {
                var platform = AutomationRules.Platform(config["Journeys:N8nWebhookUrl"]);
                var baseUrl = (config["Commerce:PublicBaseUrl"] ?? "").TrimEnd('/');
                var (outcome, detail) = await notifier.NotifyAsync(new JourneyNotice(ws.Slug, ws.Name, "Test from GrowthDesk", 0,
                    "Test: GrowthDesk can reach this workflow.", "Test", null, null, null, null, $"{baseUrl}/automations"), ct);
                result = new AutomationTestResult(AutomationRules.Journey, platform, outcome, detail);
                break;
            }
            case AutomationRules.Access:
            {
                var platform = AutomationRules.Platform(config[WebhookAccessProvider.UrlKey(ws.Slug)]);
                var r = await provider.SendAsync(ws.Slug, new AccessChange("access.granted", Guid.CreateVersion7(), ws.Slug, Guid.Empty,
                    "Test offer", "Test Member", "test.member@example.com", now.AddDays(1), "Test from GrowthDesk", true, now), ct);
                result = new AutomationTestResult(AutomationRules.Access, platform, r.State, r.Note);
                break;
            }
            default:
                throw new LotProblem(StatusCodes.Status400BadRequest, "Choose journey or access.", "flow");
        }
        await audit.WriteAsync("Test", "Automation", result.Flow, $"{access.AuditTag} {AutomationRules.Say(result.Platform)}: {result.Outcome}");
        return result;
    }
}
