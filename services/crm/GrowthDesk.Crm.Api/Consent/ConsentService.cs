using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Consent;

/// Consent per channel, with where it came from and when (Day 5). Rows are only ever added:
/// the latest row per channel is the status, and the history shows every change.
/// Saving is left to the caller, so a consent change and what caused it are saved together.
public sealed class ConsentService(CrmDb db, WorkspaceAccess access, TimeProvider clock)
{
    public static readonly ConsentChannel[] Channels = Enum.GetValues<ConsentChannel>();

    /// The latest record per channel, including rows added in this unit of work but not yet saved.
    public async Task<Dictionary<ConsentChannel, ConsentRecord>> LatestAsync(Guid contactId, CancellationToken ct)
    {
        var saved = await db.Consents.AsNoTracking().Where(c => c.ContactId == contactId).ToListAsync(ct);
        var pending = db.ChangeTracker.Entries<ConsentRecord>()
            .Where(e => e.State == EntityState.Added && e.Entity.ContactId == contactId).Select(e => e.Entity);
        return saved.Concat(pending)
            .OrderBy(c => c.At).ThenBy(c => c.Id == 0 ? long.MaxValue : c.Id)
            .GroupBy(c => c.Channel)
            .ToDictionary(g => g.Key, g => g.Last());
    }

    /// Records consent on each channel. Giving consent again after an opt-out clears the opt-out flag;
    /// channels not named here stay withdrawn until they are granted on their own.
    public void Grant(Contact contact, IEnumerable<ConsentChannel> channels, string source, string? evidence, string by, DateTime? at = null)
    {
        var when = at ?? Now();
        foreach (var ch in channels.Distinct())
            db.Consents.Add(new ConsentRecord
            {
                ContactId = contact.Id, Channel = ch, Status = ConsentStatus.Granted, Source = Cut(source, 80),
                Evidence = CutOrNull(evidence, 300), At = when, By = Cut(by, 256)
            });
        contact.OptedOutAt = null;
    }

    /// An opt-out on one channel withdraws consent on every channel: one STOP stops everything.
    public void OptOut(Contact contact, ConsentChannel on, string source, string? evidence, string by, DateTime? at = null)
    {
        var when = at ?? Now();
        foreach (var ch in Channels)
            db.Consents.Add(new ConsentRecord
            {
                ContactId = contact.Id, Channel = ch, Status = ConsentStatus.Withdrawn,
                Source = Cut(ch == on ? source : $"{source} (opted out on {SendPolicy.Name(on)})", 80),
                Evidence = CutOrNull(evidence, 300), At = when, By = Cut(by, 256)
            });
        contact.OptedOutAt = when;
    }

    /// May a message go to this contact on this channel now? Also returns the zone used and where it came from.
    /// Day 6: <paramref name="lastInboundUtc"/> is when they last wrote to us on this channel (see SendPolicy's reply window).
    public async Task<(SendDecision Decision, string Zone, string ZoneFrom)> CheckAsync(Contact contact, ConsentChannel channel,
        DateTime nowUtc, CancellationToken ct, DateTime? lastInboundUtc = null, bool liveWindow = true, string? inboundKind = null)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var (zone, from) = ContactZones.Resolve(contact.TimeZone, contact.Phone, ws.TimeZone);
        var latest = await LatestAsync(contact.Id, ct);
        ConsentStatus? status = latest.TryGetValue(channel, out var r) ? r.Status : null;
        var decision = SendPolicy.Decide(channel, status, HasAddress(contact, channel), ContactZones.FindOrUtc(zone),
            ws.TextingStartHour, ws.TextingEndHour, nowUtc, lastInboundUtc, liveWindow, inboundKind);
        return (decision, zone, from);
    }

    /// When this contact last wrote to us on this channel (Day 6 inbox), for the reply window.
    /// Day 12: a call from them counts too, for SMS and calls: someone who just rang us may be texted back (and the
    /// outbox's second check at send time must agree with the first).
    public async Task<DateTime?> LastInboundAsync(Guid contactId, ConsentChannel channel, CancellationToken ct) =>
        (await LastInboundWithKindAsync(contactId, channel, ct)).At;

    /// Day 15: the send check for "right now", with the reply window opened by their latest message or call. The reason then
    /// says what opened it ("Replying to their call from 5 minutes ago"), on the reply box, the consent panel and the AI queue.
    public async Task<(SendDecision Decision, string Zone, string ZoneFrom)> CheckNowAsync(Contact contact, ConsentChannel channel,
        DateTime nowUtc, CancellationToken ct)
    {
        var (at, kind) = await LastInboundWithKindAsync(contact.Id, channel, ct);
        return await CheckAsync(contact, channel, nowUtc, ct, at, inboundKind: kind);
    }

    /// When they last got in touch on this channel and how: Kind is "call" when a call was the latest, else null (a message).
    public async Task<(DateTime? At, string? Kind)> LastInboundWithKindAsync(Guid contactId, ConsentChannel channel, CancellationToken ct)
    {
        DateTime? called = channel is ConsentChannel.Sms or ConsentChannel.Call
            ? await db.Calls.AsNoTracking().Where(c => c.ContactId == contactId).MaxAsync(c => (DateTime?)c.At, ct)
            : null;
        if (ChannelMap.ToMessage(channel) is not { } ch) return (called, called is null ? null : "call");   // calls have no inbox messages
        var wrote = await db.InboxMessages.AsNoTracking()
            .Where(m => m.ContactId == contactId && m.Channel == ch && m.Direction == MessageDirection.In)
            .MaxAsync(m => (DateTime?)m.At, ct);
        if (called is not null && (wrote is null || called > wrote)) return (called, "call");
        return (wrote, null);
    }

    /// Messages still waiting for this contact are blocked straight away (the worker would block them anyway),
    /// and their copies in the conversation say so. Saving is left to the caller.
    public async Task<int> BlockWaitingAsync(Guid contactId, CancellationToken ct)
    {
        var waiting = await db.Outbound.Where(m => m.ContactId == contactId
            && (m.Status == OutboundStatus.Queued || m.Status == OutboundStatus.Deferred)).ToListAsync(ct);
        var now = Now();
        const string why = "Not sent: the person opted out while it was waiting.";
        foreach (var m in waiting)
        {
            m.Status = OutboundStatus.Blocked;
            m.Outcome = why;
            m.DoneAt = now;
        }
        var ids = waiting.Where(m => m.InboxMessageId != null).Select(m => m.InboxMessageId!.Value).ToList();
        if (ids.Count > 0)
            foreach (var im in await db.InboxMessages.Where(x => ids.Contains(x.Id)).ToListAsync(ct))
            {
                im.Status = MessageStatus.Blocked;
                im.Detail = why;
                im.StatusAt = now;
            }
        return waiting.Count;
    }

    public static bool HasAddress(Contact c, ConsentChannel channel) => channel switch
    {
        ConsentChannel.Email => c.Email is not null,
        ConsentChannel.Telegram => c.TelegramChatId is not null,   // linked when they message the bot (Day 6 inbox)
        _ => c.Phone is not null,
    };

    /// The channels a "yes, keep me updated" box covers for this person: email if they gave one, SMS and WhatsApp
    /// if they gave a phone. Calls and Telegram need their own, explicit consent.
    public static IEnumerable<ConsentChannel> BroadConsent(Contact c)
    {
        if (c.Email is not null) yield return ConsentChannel.Email;
        if (c.Phone is not null)
        {
            yield return ConsentChannel.Sms;
            yield return ConsentChannel.WhatsApp;
        }
    }

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private static string? CutOrNull(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : Cut(s.Trim(), max);
}
