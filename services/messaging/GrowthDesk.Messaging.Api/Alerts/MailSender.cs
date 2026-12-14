using System.Net.Http.Json;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace GrowthDesk.Messaging.Api.Alerts;

public sealed record MailAttachment(string FileName, byte[] Content, string ContentType);

public sealed class MailSender(IOptions<SmtpOptions> options, IConfiguration config)
{
    // One shared client; the timeout makes a stuck send fail instead of hanging the request.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public Task SendAsync(IEnumerable<string> to, string subject, string body, CancellationToken ct) =>
        SendAsync(to, subject, body, [], ct);

    public async Task SendAsync(IEnumerable<string> to, string subject, string body,
        IReadOnlyCollection<MailAttachment> attachments, CancellationToken ct)
    {
        var apiKey = config["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(apiKey))
            await SendViaBrevoAsync(apiKey, to, subject, body, attachments, ct);
        else
            await SendViaSmtpAsync(to, subject, body, attachments, ct);
    }

    // HTTPS (port 443): works on Render's free tier, which blocks SMTP ports.
    private async Task SendViaBrevoAsync(string apiKey, IEnumerable<string> to, string subject,
        string body, IReadOnlyCollection<MailAttachment> attachments, CancellationToken ct)
    {
        var from = MailboxAddress.Parse(options.Value.From);
        var payload = new Dictionary<string, object?>
        {
            ["sender"] = new { email = from.Address, name = string.IsNullOrWhiteSpace(from.Name) ? "GrowthDesk" : from.Name },
            ["to"] = to.Select(a => new { email = MailboxAddress.Parse(a).Address }).ToArray(),
            ["subject"] = subject,
            ["textContent"] = body,
        };
        if (attachments.Count > 0)
            payload["attachment"] = attachments
                .Select(a => new { name = a.FileName, content = Convert.ToBase64String(a.Content) })
                .ToArray();

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Add("api-key", apiKey);
        request.Headers.Add("accept", "application/json");

        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Brevo rejected the email ({(int)response.StatusCode}): {detail}");
        }
    }

    // SMTP: used locally (Mailpit) when no Brevo key is configured.
    private async Task SendViaSmtpAsync(IEnumerable<string> to, string subject, string body,
        IReadOnlyCollection<MailAttachment> attachments, CancellationToken ct)
    {
        var o = options.Value;
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(o.From));
        foreach (var address in to) message.To.Add(MailboxAddress.Parse(address));
        message.Subject = subject;

        var builder = new BodyBuilder { TextBody = body };
        foreach (var a in attachments) builder.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
        message.Body = builder.ToMessageBody();

        var security = Enum.TryParse<SecureSocketOptions>(o.Security, ignoreCase: true, out var parsed)
            ? parsed
            : SecureSocketOptions.StartTls;
        using var smtp = new SmtpClient { Timeout = 15000 };
        await smtp.ConnectAsync(o.Host, o.Port, security, ct);
        if (!string.IsNullOrEmpty(o.User)) await smtp.AuthenticateAsync(o.User, o.Password, ct);
        await smtp.SendAsync(FormatOptions.Default, message, ct);
        await smtp.DisconnectAsync(true, ct);
    }
}