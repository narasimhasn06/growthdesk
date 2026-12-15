namespace GrowthDesk.Messaging.Api.Channels;

/// Day 6 switches for the channels (section "Channels").
public sealed class ChannelsOptions
{
    /// Off (the default): SMS and WhatsApp only really go to the numbers in TestRecipients, and email to anyone else
    /// goes to SMTP (Mailpit locally) instead of Brevo. Everything else is a dry run. The demo contacts have
    /// invented numbers and addresses, so this keeps real messages away from strangers and the providers' bills down.
    public bool LiveSend { get; set; }

    /// Comma-separated phones (E.164) and email addresses that may get real messages while LiveSend is off:
    /// your own phone and inbox.
    public string TestRecipients { get; set; } = "";

    /// The public https address the providers call (a tunnel locally, the gateway's address on Render), e.g.
    /// https://api.growthdesk.narasimhasn.com. Twilio signs the full URL it calls, so its signature is checked
    /// against this; Twilio delivery receipts are asked for only when it is set.
    public string PublicBaseUrl { get; set; } = "";

    public bool IsTestRecipient(string to)
    {
        var target = Key(to);
        return target.Length > 0 && Recipients().Any(r => Key(r) == target);
    }

    /// The list as written: commas or semicolons between entries; spaces inside a number are fine ("+44 7700 900101").
    public IEnumerable<string> Recipients() =>
        TestRecipients.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => r.Length > 0);

    /// Emails compare without case; phones by their digits, so "+44 7700 900101" and "447700900101" match.
    private static string Key(string s)
    {
        s = s.Trim();
        return s.Contains('@') ? s.ToLowerInvariant() : new string(s.Where(char.IsAsciiDigit).ToArray());
    }
}

/// The mailbox the inbox reads (section "Imap"). Empty Host = email is not read. Locally it is GreenMail
/// (harbourline@growthdesk.local); in production any IMAP mailbox with an app password.
public sealed class ImapOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 993;
    public string Security { get; set; } = "SslOnConnect";   // None | StartTls | SslOnConnect
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string Address { get; set; } = "";                // the mailbox's address, if it differs from User
    public string Folder { get; set; } = "INBOX";
    public int PollSeconds { get; set; } = 60;

    public string MailboxAddress => (Address.Length > 0 ? Address : User).Trim().ToLowerInvariant();
}

/// Where the CRM service is (section "Crm"), for filing inbound messages.
public sealed class CrmOptions
{
    public string BaseUrl { get; set; } = "";
}
