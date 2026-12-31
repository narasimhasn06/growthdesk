using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Consent;

/// Hands one message to its channel and says what happened. Day 5's dry run is below; Day 6's ChannelSender
/// (Inbox/ChannelSender.cs) hands it to the Messaging service: Brevo, Twilio, the Meta Cloud API and Telegram.
/// It throws ChannelRefusedException when the provider refuses it, ChannelUnavailableException when it can't be reached.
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
        return Task.FromResult(message.Channel == ConsentChannel.Call
            ? $"Dry run: calls are made by the voice agent (Days 10–16), not the outbox. Would have called {to}."
            : $"Dry run: would have sent by {SendPolicy.Name(message.Channel)} to {to} (the Messaging service is not connected).");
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
                    .Where(m => (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred) && m.NotBefore <= nowUtc
                        // Day 36: messages of a paused journey wait with it
                        && !db.JourneyEnrollments.IgnoreQueryFilters().Any(e => e.Id == m.JourneyEnrollmentId
                            && db.Journeys.IgnoreQueryFilters().Any(j => j.Id == e.JourneyId && j.PausedAt != null)))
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
            var inbox = sp.GetRequiredService<InboxService>();

            foreach (var (_, id) in group)
            {
                var msg = await db.Outbound.FirstOrDefaultAsync(m => m.Id == id
                    && (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred), ct);
                if (msg is null) continue;                    // handled since the list was read
                if (msg.JourneyEnrollmentId is { } enrollment && await db.JourneyEnrollments.AnyAsync(e => e.Id == enrollment
                        && db.Journeys.Any(j => j.Id == e.JourneyId && j.PausedAt != null), ct)) continue;   // Day 36: paused since then
                var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == msg.ContactId, ct);
                msg.Attempts++;
                if (contact is null)
                {
                    Finish(msg, OutboundStatus.Blocked, "The contact no longer exists.", nowUtc);
                }
                else
                {
                    var lastIn = await consent.LastInboundAsync(contact.Id, msg.Channel, ct);
                    var (decision, _, _) = await consent.CheckAsync(contact, msg.Channel, nowUtc, ct, lastIn);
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
                            catch (ChannelUnavailableException ex) when (msg.Attempts < MaxAttempts)
                            {
                                // Day 6: the Messaging service is restarting or down; try again in a couple of minutes.
                                log.LogWarning("Message {Id} not sent yet (attempt {Attempt}): {Reason}", msg.Id, msg.Attempts, ex.Message);
                                msg.Status = OutboundStatus.Queued;
                                msg.NotBefore = nowUtc.AddMinutes(2);
                                msg.Outcome = Cut($"Attempt {msg.Attempts} failed, trying again: {ex.Message}");
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                log.LogWarning("Message {Id} not sent: {Reason}", msg.Id, ex.Message);
                                Finish(msg, OutboundStatus.Failed, "The channel refused it: " + ex.Message, nowUtc);
                            }
                            break;
                    }
                }
                await inbox.SyncAsync(msg, contact, ct);   // Day 6: the conversation copy follows
                await db.SaveChangesAsync(ct);
                done++;
            }
        }
        return done;
    }

    private const int MaxAttempts = 5;

    private static void Finish(OutboundMessage m, OutboundStatus status, string outcome, DateTime now)
    {
        m.Status = status;
        m.Outcome = Cut(outcome);
        m.DoneAt = now;
    }

    private static string Cut(string s) => s.Length <= 200 ? s : s[..199] + "…";
}

/// Day 10: wakes the send worker as soon as a reply is queued (the bot's replies, a team member's reply), so it
/// leaves within seconds instead of at the next poll. Wakes made while the worker is busy fold into one.
public sealed class OutboxSignal
{
    private readonly SemaphoreSlim wake = new(0, 1);

    public void Wake()
    {
        try { if (wake.CurrentCount == 0) wake.Release(); }
        catch (SemaphoreFullException) { /* already awake */ }
    }

    /// Waits for a wake or the timeout, whichever comes first.
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => wake.WaitAsync(timeout, ct);
}

/// Runs OutboxProcessor every Outbox:PollSeconds (30 by default; 0 switches the worker off, as the tests do) and
/// whenever OutboxSignal is woken.
public sealed class DeferredSendWorker(OutboxProcessor processor, OutboxSignal signal, IConfiguration config, TimeProvider clock,
    ILogger<DeferredSendWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var seconds = config.GetValue("Outbox:PollSeconds", 30);
        if (seconds <= 0)
        {
            log.LogInformation("Send worker is off (Outbox:PollSeconds = 0)");
            return;
        }
        var every = TimeSpan.FromSeconds(Math.Max(5, seconds));
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await signal.WaitAsync(every, ct);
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
