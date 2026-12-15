using System.Text.Json;
using GrowthDesk.Messaging.Api.Channels;

namespace GrowthDesk.Messaging.Tests;

/// Day 9: the Cloud API body for a plain WhatsApp message and for an approved template. No network.
public sealed class WhatsAppTemplateTests
{
    [Fact]
    public void A_message_without_a_template_is_plain_text_to_the_digits_of_the_number()
    {
        var json = JsonSerializer.SerializeToElement(ChannelDispatcher.WhatsAppPayload("+44 7700 900101", "Hello", null, null, null));
        Assert.Equal("447700900101", json.GetProperty("to").GetString());
        Assert.Equal("text", json.GetProperty("type").GetString());
        Assert.Equal("Hello", json.GetProperty("text").GetProperty("body").GetString());
        Assert.False(json.TryGetProperty("template", out _));
    }

    [Fact]
    public void A_template_carries_its_name_language_and_body_values_in_order()
    {
        var json = JsonSerializer.SerializeToElement(ChannelDispatcher.WhatsAppPayload("+447700900101", "Hi Olivia",
            "gd_speed_to_lead", "en_GB", ["Olivia", "Harbourline Estates"]));
        Assert.Equal("template", json.GetProperty("type").GetString());
        var t = json.GetProperty("template");
        Assert.Equal("gd_speed_to_lead", t.GetProperty("name").GetString());
        Assert.Equal("en_GB", t.GetProperty("language").GetProperty("code").GetString());
        var body = t.GetProperty("components")[0];
        Assert.Equal("body", body.GetProperty("type").GetString());
        Assert.Equal(new[] { "Olivia", "Harbourline Estates" },
            body.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("text").GetString()).ToArray());

        var bare = JsonSerializer.SerializeToElement(ChannelDispatcher.WhatsAppPayload("+447700900101", "x", "hello_world", "en_US", null));
        Assert.False(bare.GetProperty("template").TryGetProperty("components", out _));   // Meta's hello_world has no values
    }
}
