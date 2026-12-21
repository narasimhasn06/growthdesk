namespace GrowthDesk.Crm.Api.Automations;

/// Day 23: which automation platform a webhook URL belongs to, and how to show it without giving the URL away (a Zapier
/// or Make hook URL works for anyone who has it, so the page shows the host and the last few characters only).
public static class AutomationRules
{
    public const string Journey = "journey", Access = "access";

    public static string? Platform(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return null;
        var host = u.Host.ToLowerInvariant();
        if (host == "zapier.com" || host.EndsWith(".zapier.com", StringComparison.Ordinal)) return "Zapier";
        if (host == "make.com" || host.EndsWith(".make.com", StringComparison.Ordinal)
            || host.EndsWith(".integromat.com", StringComparison.Ordinal)) return "Make";
        if (host.Contains("n8n", StringComparison.Ordinal) || u.AbsolutePath.StartsWith("/webhook/", StringComparison.Ordinal)) return "n8n";
        return "Webhook";
    }

    /// "hooks.zapier.com/…a1b2". Nothing for a URL that isn't one.
    public static string? Mask(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var path = u.AbsolutePath.TrimEnd('/');
        return path.Length <= 1 ? u.Host : $"{u.Host}/…{path[^Math.Min(4, path.Length - 1)..]}";
    }

    /// "n8n", "Zapier", "Make" or "the webhook", for sentences.
    public static string Say(string? platform) => platform is null or "Webhook" ? "the webhook" : platform;
}
