namespace GrowthDesk.Crm.Api.Consent;

/// Which time zone texting hours use for a contact: the one set on the contact, else a guess from the phone's
/// country code, else the workspace's. The guess is only a guess: an expat with a UK mobile who lives in Dubai
/// needs the zone set on the contact (the Falcon demo families are set that way).
public static class ContactZones
{
    // Longest codes first, so +971 is not read as +9x and +353 not as +35.
    private static readonly (string Prefix, string Zone)[] ByPrefix =
    [
        ("+971", "Asia/Dubai"), ("+966", "Asia/Riyadh"), ("+974", "Asia/Qatar"), ("+973", "Asia/Bahrain"),
        ("+965", "Asia/Kuwait"), ("+968", "Asia/Muscat"), ("+353", "Europe/Dublin"),
        ("+44", "Europe/London"), ("+91", "Asia/Kolkata"), ("+61", "Australia/Sydney"), ("+1", "America/New_York"),
    ];

    /// The zone id and where it came from: "contact", "phone +971" or "workspace".
    public static (string Zone, string From) Resolve(string? contactZone, string? phone, string workspaceZone)
    {
        if (!string.IsNullOrWhiteSpace(contactZone) && Find(contactZone) is not null) return (contactZone, "contact");
        if (!string.IsNullOrEmpty(phone))
            foreach (var (prefix, zone) in ByPrefix)
            {
                if (!phone.StartsWith(prefix, StringComparison.Ordinal)) continue;
                // +1 spans six US zones and Canada: a workspace in the Americas knows its own customers better.
                if (zone == workspaceZone || (prefix == "+1" && workspaceZone.StartsWith("America/", StringComparison.Ordinal)))
                    break;
                return (zone, $"phone {prefix}");
            }
        return (workspaceZone, "workspace");
    }

    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }

    public static TimeZoneInfo FindOrUtc(string? id) => Find(id) ?? TimeZoneInfo.Utc;

    /// Accepts IANA ids only ("Asia/Dubai"), so the same value works on Windows and in the Linux containers.
    public static bool IsIana(string id) =>
        id.Contains('/') && Find(id) is not null && !id.Contains(' ');
}
