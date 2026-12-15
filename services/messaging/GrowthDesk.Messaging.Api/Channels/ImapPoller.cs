using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace GrowthDesk.Messaging.Api.Channels;

/// Reads new email from one IMAP mailbox every Imap:PollSeconds and files each message in the CRM inbox (Day 6).
/// A message is marked \Seen only after the CRM has filed it, so nothing is lost while the CRM is down.
/// Auto-replies (out-of-office, bounces) and mail the mailbox sent itself are marked read and skipped.
public sealed class ImapPoller(IOptions<ImapOptions> options, CrmClient crm, ILogger<ImapPoller> log) : BackgroundService
{
    private string? lastProblem;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Host))
        {
            log.LogInformation("IMAP: no mailbox set (Imap:Host), so email is not read");
            return;
        }
        log.LogInformation("IMAP: reading {Mailbox} on {Host}:{Port} every {Seconds}s", o.MailboxAddress, o.Host, o.Port, o.PollSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(10, o.PollSeconds)));
        try
        {
            do
            {
                try
                {
                    var filed = await PollOnceAsync(ct);
                    if (filed > 0) log.LogInformation("IMAP: {Count} new email(s) filed", filed);
                    lastProblem = null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Warn once per kind of problem, not every minute.
                    if (lastProblem != ex.Message) log.LogWarning("IMAP: could not read {Mailbox}: {Reason}", o.MailboxAddress, ex.Message);
                    lastProblem = ex.Message;
                }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    public async Task<int> PollOnceAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!crm.IsConfigured) throw new InvalidOperationException("the CRM connection (Crm:BaseUrl, Internal:Key) is not set");
        using var client = new ImapClient { Timeout = 20000 };
        var security = Enum.TryParse<SecureSocketOptions>(o.Security, true, out var s) ? s : SecureSocketOptions.SslOnConnect;
        await client.ConnectAsync(o.Host, o.Port, security, ct);
        await client.AuthenticateAsync(o.User, o.Password, ct);
        var folder = string.Equals(o.Folder, "INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox : await client.GetFolderAsync(o.Folder, ct);
        await folder.OpenAsync(FolderAccess.ReadWrite, ct);

        var filed = 0;
        foreach (var uid in (await folder.SearchAsync(SearchQuery.NotSeen, ct)).Take(25))
        {
            var message = await folder.GetMessageAsync(uid, ct);
            var inbound = ToInbound(message, o.MailboxAddress);
            if (inbound is not null)
            {
                await crm.FileAsync(inbound, ct);   // throws if the CRM is down: the mail stays unread for next time
                filed++;
            }
            await folder.AddFlagsAsync(uid, MessageFlags.Seen, true, ct);
        }
        await client.DisconnectAsync(true, ct);
        return filed;
    }

    /// The inbox's view of one email, or null for mail that isn't from a person (auto-replies, our own copies).
    public static Inbound? ToInbound(MimeMessage message, string mailbox)
    {
        var from = message.From.Mailboxes.FirstOrDefault();
        if (from is null || from.Address.Equals(mailbox, StringComparison.OrdinalIgnoreCase)) return null;
        var auto = message.Headers["Auto-Submitted"];
        if (!string.IsNullOrEmpty(auto) && !auto.Equals("no", StringComparison.OrdinalIgnoreCase)) return null;
        if (message.Headers["X-Autoreply"] is { Length: > 0 } || from.Address.StartsWith("mailer-daemon@", StringComparison.OrdinalIgnoreCase))
            return null;

        var text = message.TextBody is { Length: > 0 } t ? t : EmailText.FromHtml(message.HtmlBody);
        var body = EmailText.NewText(text);
        var attachments = message.Attachments.Count();
        if (attachments > 0) body = (body + $"\n[{attachments} attachment{(attachments == 1 ? "" : "s")}]").Trim();
        if (body.Length == 0) body = "(no text)";
        return new Inbound("Email", mailbox, from.Address.ToLowerInvariant(), string.IsNullOrWhiteSpace(from.Name) ? null : from.Name,
            string.IsNullOrWhiteSpace(message.Subject) ? null : message.Subject.Trim(), body,
            string.IsNullOrEmpty(message.MessageId) ? null : message.MessageId, message.Date.UtcDateTime);
    }
}
