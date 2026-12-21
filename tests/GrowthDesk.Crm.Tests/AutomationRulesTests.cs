using GrowthDesk.Crm.Api.Automations;

namespace GrowthDesk.Crm.Tests;

/// Day 23: telling n8n, Zapier and Make apart by their webhook URL, and showing a hook URL without giving it away.
public sealed class AutomationRulesTests
{
    [Theory]
    [InlineData("https://hooks.zapier.com/hooks/catch/123456/abcdef/", "Zapier")]
    [InlineData("https://hook.eu2.make.com/a1b2c3d4e5", "Make")]
    [InlineData("https://hook.integromat.com/a1b2c3", "Make")]
    [InlineData("http://n8n:5678/webhook/growthdesk-journey", "n8n")]
    [InlineData("https://narasimha.app.n8n.cloud/webhook/growthdesk-access", "n8n")]
    [InlineData("https://example.com/hooks/access", "Webhook")]
    [InlineData("", null)]
    [InlineData("not a url", null)]
    [InlineData("ftp://hooks.zapier.com/x", null)]
    [InlineData("https://zapier.com.evil.example/hooks", "Webhook")]
    public void A_url_names_its_platform(string url, string? platform) => Assert.Equal(platform, AutomationRules.Platform(url));

    [Fact]
    public void A_hook_url_is_shown_by_its_host_and_last_characters()
    {
        Assert.Equal("hooks.zapier.com/…cdef", AutomationRules.Mask("https://hooks.zapier.com/hooks/catch/123456/abcdef/"));
        Assert.Equal("hook.eu2.make.com/…d4e5", AutomationRules.Mask("https://hook.eu2.make.com/a1b2c3d4e5"));
        Assert.Equal("example.com", AutomationRules.Mask("https://example.com/"));
        Assert.Null(AutomationRules.Mask(null));
        Assert.Equal(("Zapier", "the webhook", "the webhook"), (AutomationRules.Say("Zapier"), AutomationRules.Say("Webhook"), AutomationRules.Say(null)));
    }
}
