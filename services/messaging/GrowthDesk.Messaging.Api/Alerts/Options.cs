namespace GrowthDesk.Messaging.Api.Alerts;

public sealed class AlertOptions
{
    public int PollSeconds { get; set; } = 30;
    public string BaseUrl { get; set; } = "http://localhost:5174";   // links in emails
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    public string Security { get; set; } = "None";                    // None | StartTls | SslOnConnect
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "alerts@growthdesk.local";
}

public sealed class SupportOptions
{
    public string Email { get; set; } = "";            // where reports go; empty = the active alert recipients
    public string SlackWebhookUrl { get; set; } = "";   // Slack incoming webhook; empty = email only
}
