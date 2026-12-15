using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Consent;

/// Hands one message to its channel and says what happened. Day 5 has only the dry run below;
/// Day 6 adds Brevo (email), Twilio (SMS) and the Meta Cloud API (WhatsApp) behind this same interface.
public interface IOutboundSender
{
    Task<string> SendAsync(Contact contact, OutboundMessage message, CancellationToken ct);
}

public sealed class DryRunSender(ILogger<DryRunSender> log) : IOutboundSender
{
    public Task<string> SendAsync(Contact contact, OutboundMessage message, CancellationToken ct)
    {
        var to = message.Channel == ConsentChannel.Email ? MaskEmail(contact.Email) : MaskPhone(contact.Phone);
        log.LogInformation("Dry run: {Channel} message {Id} to {To} not sent", message.Channel, message.Id, to);
        return Task.FromResult($"Dry run: would have sent by {SendPolicy.Name(message.Channel)} to {to}. Real sending starts on Day 6.");
    }

    internal static string MaskEmail(string? email) =>
        email is null || email.IndexOf('@') < 1 ? "(none)" : email[0] + "***" + email[email.IndexOf('@')..];

    internal static string MaskPhone(string? phone) =>
        phone is null || phone.Length < 6 ? "(none)" : phone[..3] + "…" + phone[^3..];
}

/// The deferred-send step (the ClaimsDesk pattern): every due message is checked against consent and texting
/// hours again at send time, because a STOP can arrive while it waits. Then it is sent, deferred again or blocked.
/// Works across workspaces, switching the tenant for each one so the workspace guard still checks every save.
public sealed class OutboxProcessor(IServiceScopeFactory scopes, ILogger<OutboxProcessor> log)
{
    public async Task<int> ProcessDueAsync(DateTime nowUtc, CancellationToken ct, int max = 200)
    {
        List<(Guid WorkspaceId, Guid Id)> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrmDb>();
            due = (await db.Outbound.IgnoreQueryFilters()
                    .Where(m => (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred) && m.NotBefore <= nowUtc)
                    .OrderBy(m => m.NotBefore).Take(max)
                    .Select(m => new { m.WorkspaceId, m.Id })
                    .ToListAsync(ct))
                .Select(m => (m.WorkspaceId, m.Id)).ToList();
        }

        var done = 0;
        foreach (var group in due.GroupBy(d => d.WorkspaceId))
        {
            await using var scope = scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == group.Key, ct);
            if (ws is null) continue;
            sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            var consent = sp.GetRequiredService<ConsentService>();
            var sender = sp.GetRequiredService<IOutboundSender>();

            foreach (var (_, id) in group)
            {
                var msg = await db.Outbound.FirstOrDefaultAsync(m => m.Id == id
                    && (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred), ct);
                if (msg is null) continue;                    // handled since the list was read
                var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == msg.ContactId, ct);
                msg.Attempts++;
                if (contact is null)
                {
                    Finish(msg, OutboundStatus.Blocked, "The contact no longer exists.", nowUtc);
                }
                else
                {
                    var (decision, _, _) = await consent.CheckAsync(contact, msg.Channel, nowUtc, ct);
                    switch (decision.Verdict)
                    {
                        case SendVerdict.Blocked:
                            Finish(msg, OutboundStatus.Blocked, "Not sent: " + decision.Reason, nowUtc);
                            break;
                        case SendVerdict.Deferred:
                            msg.Status = OutboundStatus.Deferred;
                            msg.NotBefore = decision.NotBeforeUtc!.Value;
                            msg.Outcome = Cut(decision.Reason);
                            break;
                        default:
                            try { Finish(msg, OutboundStatus.Sent, await sender.SendAsync(contact, msg, ct), nowUtc); }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                log.LogWarning("Message {Id} not sent: {Reason}", msg.Id, ex.Message);
                                Finish(msg, OutboundStatus.Failed, "The channel refused it: " + ex.Message, nowUtc);
                            }
                            break;
                    }
                }
                await db.SaveChangesAsync(ct);
                done++;
            }
        }
        return done;
    }

    private static void Finish(OutboundMessage m, OutboundStatus status, string outcome, DateTime now)
    {
        m.Status = status;
        m.Outcome = Cut(outcome);
        m.DoneAt = now;
    }

    private static string Cut(string s) => s.Length <= 200 ? s : s[..199] + "…";
}

/// Runs OutboxProcessor every Outbox:PollSeconds (30 by default).
public sealed class DeferredSendWorker(OutboxProcessor processor, IConfiguration config, TimeProvider clock,
    ILogger<DeferredSendWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, config.GetValue("Outbox:PollSeconds", 30))));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await processor.ProcessDueAsync(clock.GetUtcNow().UtcDateTime, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("Send check failed: {Reason}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
