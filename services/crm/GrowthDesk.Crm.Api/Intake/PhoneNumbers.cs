namespace GrowthDesk.Crm.Api.Intake;

/// Turns a phone number as people type it into E.164 (+447700900101), so the same number always
/// matches itself however it was written. Numbers with a + or 00 prefix are taken as international;
/// anything else is read in the workspace's default country. This checks shape and length only,
/// not whether a number is in service: the demo data uses the UK's and the US's reserved drama ranges.
public static class PhoneNumbers
{
    private sealed record Country(string CallingCode, string? TrunkPrefix, int MinNational, int MaxNational);

    // National significant number lengths, without the trunk prefix.
    private static readonly Dictionary<string, Country> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GB"] = new("44", "0", 9, 10),
        ["IE"] = new("353", "0", 7, 9),
        ["US"] = new("1", "1", 10, 10),
        ["CA"] = new("1", "1", 10, 10),
        ["AE"] = new("971", "0", 8, 9),
        ["IN"] = new("91", "0", 10, 10),
        ["AU"] = new("61", "0", 9, 9),
    };

    public static IReadOnlyCollection<string> SupportedCountries => Countries.Keys;

    public static bool IsSupportedCountry(string? code) => code is not null && Countries.ContainsKey(code);

    /// E.164 for <paramref name="raw"/>, or null when it can't be read as a phone number.
    public static string? Normalize(string? raw, string? defaultCountry)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim().Replace("(0)", "");   // "+44 (0)7700 900101" is a UK habit
        if (text.Length > 40) return null;

        var international = false;
        var digits = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsAsciiDigit(ch)) digits.Append(ch);
            else if (ch == '+' && digits.Length == 0 && !international) international = true;
            else if (ch is ' ' or '-' or '(' or ')' or '.' or '/') continue;
            else return null;                       // letters, extensions, anything unexpected
        }
        var d = digits.ToString();
        if (!international && d.StartsWith("00", StringComparison.Ordinal))
        {
            international = true;
            d = d[2..];
        }
        if (international) return IsE164Length(d) && d[0] != '0' ? "+" + d : null;

        if (defaultCountry is null || !Countries.TryGetValue(defaultCountry, out var c)) return null;
        var national = d;
        if (c.TrunkPrefix is { } trunk && national.StartsWith(trunk, StringComparison.Ordinal)
            && national.Length - trunk.Length >= c.MinNational)
            national = national[trunk.Length..];
        else if (national.StartsWith(c.CallingCode, StringComparison.Ordinal)
                 && national.Length - c.CallingCode.Length is var rest && rest >= c.MinNational && rest <= c.MaxNational)
            national = national[c.CallingCode.Length..];   // country code typed without the +
        if (national.Length < c.MinNational || national.Length > c.MaxNational || national[0] == '0') return null;
        return "+" + c.CallingCode + national;
    }

    private static bool IsE164Length(string digits) => digits.Length is >= 8 and <= 15;

    /// A best guess at the country for a workspace that has none yet, from its time zone.
    public static string CountryForTimeZone(string timeZone) => timeZone switch
    {
        "Europe/London" => "GB",
        "Europe/Dublin" => "IE",
        "Asia/Dubai" => "AE",
        "Asia/Kolkata" or "Asia/Calcutta" => "IN",
        "Australia/Sydney" or "Australia/Melbourne" => "AU",
        "America/Toronto" or "America/Vancouver" => "CA",
        _ when timeZone.StartsWith("America/", StringComparison.Ordinal) => "US",
        _ => "GB"
    };
}
