using GrowthDesk.Crm.Api.Data;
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
    public async Task<(SendDecision Decision, string Zone, string ZoneFrom)> CheckAsync(Contact contact, ConsentChannel channel,
        DateTime nowUtc, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var (zone, from) = ContactZones.Resolve(contact.TimeZone, contact.Phone, ws.TimeZone);
        var latest = await LatestAsync(contact.Id, ct);
        ConsentStatus? status = latest.TryGetValue(channel, out var r) ? r.Status : null;
        var decision = SendPolicy.Decide(channel, status, HasAddress(contact, channel), ContactZones.FindOrUtc(zone),
            ws.TextingStartHour, ws.TextingEndHour, nowUtc);
        return (decision, zone, from);
    }

    public static bool HasAddress(Contact c, ConsentChannel channel) => channel switch
    {
        ConsentChannel.Email => c.Email is not null,
        ConsentChannel.Telegram => false,            // Telegram chats are linked to contacts by the inbox (Day 6)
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
