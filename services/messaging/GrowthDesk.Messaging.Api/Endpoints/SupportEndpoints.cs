using System.Security.Claims;
using GrowthDesk.Messaging.Api.Alerts;
using GrowthDesk.Messaging.Api.Data;
using GrowthDesk.Shared.Audit;
using GrowthDesk.Shared.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Messaging.Api.Endpoints;

public static class SupportEndpoints
{
    private const int MaxScreenshotBytes = 5 * 1024 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static void MapSupportEndpoints(this WebApplication app) =>
        app.MapPost("/api/support/reports", Report).RequireAuthorization(Policies.Read).DisableAntiforgery();

    private static async Task<IResult> Report(HttpRequest request, ClaimsPrincipal user, MessagingDb db, MailSender mail,
        IHttpClientFactory http, IOptions<SupportOptions> support, IAuditLog audit, TimeProvider clock,
        ILoggerFactory logs, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            return Results.Problem("Send the report as a form.", statusCode: StatusCodes.Status400BadRequest);
        var form = await request.ReadFormAsync(ct);
        var shot = form.Files.GetFile("screenshot");
        if (shot is null || shot.Length == 0 || shot.Length > MaxScreenshotBytes)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["screenshot"] = ["Attach a screenshot of up to 5 MB."] });

        var bytes = new byte[shot.Length];
        await using (var stream = shot.OpenReadStream()) await stream.ReadExactlyAsync(bytes, ct);
        if (!bytes.AsSpan().StartsWith(PngSignature))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["screenshot"] = ["The screenshot must be a PNG image."] });

        var note = Clean(form["note"], 1000);
        var page = Clean(form["pageUrl"], 300);
        var browser = Clean(form["userAgent"], 300);
        var correlation = Clean(form["correlationId"], 64);
        var email = user.FindFirstValue("email") ?? "unknown";
        var now = clock.GetUtcNow().UtcDateTime;
        var reportId = Guid.NewGuid().ToString("N")[..10];
        var log = logs.CreateLogger("GrowthDesk.Support");

        var body = $"""
            Problem report {reportId} from {email}
            Time: {now:yyyy-MM-dd HH:mm:ss} UTC
            Page: {page}
            Browser: {browser}
            Last correlation id: {(correlation.Length > 0 ? correlation : "none")}

            Note:
            {(note.Length > 0 ? note : "(no note)")}

            The screenshot is attached. Personal details were hidden in the browser before it was taken.
            """;

        var to = new List<string>();
        if (support.Value.Email.Length > 0) to.Add(support.Value.Email);
        else to = await db.Recipients.AsNoTracking().Where(r => r.Enabled).Select(r => r.Email).ToListAsync(ct);

        var sent = new List<string>();
        if (to.Count > 0)
        {
            try
            {
                await mail.SendAsync(to, $"[GrowthDesk] Problem report {reportId}", body,
                    [new MailAttachment($"screenshot-{reportId}.png", bytes, "image/png")], ct);
                sent.Add("email");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Support email not sent: {Reason}", ex.Message);
            }
        }

        if (support.Value.SlackWebhookUrl.Length > 0)
        {
            try
            {
                // No note and no screenshot here: Slack gets only what support needs to look it up.
                var text = $"New problem report {reportId} from {email} on {page}. Correlation id: {(correlation.Length > 0 ? correlation : "none")}. Details and screenshot are in the support inbox.";
                using var res = await http.CreateClient("slack").PostAsJsonAsync(support.Value.SlackWebhookUrl, new { text }, ct);
                if (res.IsSuccessStatusCode) sent.Add("slack");
                else log.LogWarning("Slack answered {Status}", (int)res.StatusCode);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Slack notice not sent: {Reason}", ex.Message);
            }
        }

        db.History.Add(new AlertHistory
        {
            At = now, Kind = "Support", Key = $"Support:{reportId}", Subject = $"Problem report {reportId} from {email}",
            Recipients = to.Count, Result = sent.Count > 0 ? "Sent" : "Failed"
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("SupportReport", "Page", reportId, page);

        return sent.Count > 0
            ? Results.Ok(new { reportId, sentTo = sent })
            : Results.Problem("The report couldn't be delivered. Please try again in a minute.", statusCode: StatusCodes.Status502BadGateway);
    }

    private static string Clean(string? value, int max)
    {
        var text = (value ?? "").Replace('\r', ' ').Trim();
        return text.Length <= max ? text : text[..max];
    }
}