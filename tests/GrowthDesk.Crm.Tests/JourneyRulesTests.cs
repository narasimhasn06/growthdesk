using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Journeys;

namespace GrowthDesk.Crm.Tests;

/// Day 9: the pure parts of journeys - placeholders, channel choice, birthdays, step checks, when WhatsApp needs a
/// template, and the dashboard's median. No database.
public sealed class JourneyRulesTests
{
    private static readonly JourneyContext Olivia = new("Olivia", "Grant", "Harbourline Estates", "Ben", "Sell 3-bed semi",
        "Valuation booked", "https://example.com/review");

    [Fact]
    public void Render_fills_every_known_placeholder_and_leaves_unknown_ones()
    {
        var text = JourneyRules.Render("Hi {first_name}, {owner} from {workspace} here about {lead_title} ({stage}). {review_link} {nickname}", Olivia);
        Assert.Equal("Hi Olivia, Ben from Harbourline Estates here about Sell 3-bed semi (Valuation booked). https://example.com/review {nickname}", text);
    }

    [Fact]
    public void Unknown_lists_each_bad_placeholder_once()
    {
        Assert.Equal(new[] { "nickname", "price" }, JourneyRules.Unknown("{first_name} {nickname} {price} {nickname}"));
        Assert.Empty(JourneyRules.Unknown(null));
    }

    [Fact]
    public void Best_prefers_WhatsApp_then_SMS_then_email_and_a_fixed_channel_stays_put()
    {
        var all = new Dictionary<ConsentChannel, ConsentStatus> { [ConsentChannel.WhatsApp] = ConsentStatus.Granted, [ConsentChannel.Sms] = ConsentStatus.Granted };
        var smsOnly = new Dictionary<ConsentChannel, ConsentStatus> { [ConsentChannel.WhatsApp] = ConsentStatus.Withdrawn, [ConsentChannel.Sms] = ConsentStatus.Granted };
        var none = new Dictionary<ConsentChannel, ConsentStatus>();
        Assert.Equal(ConsentChannel.WhatsApp, JourneyRules.PickChannel(JourneyChannel.Best, all, hasPhone: true, hasEmail: true));
        Assert.Equal(ConsentChannel.Sms, JourneyRules.PickChannel(JourneyChannel.Best, smsOnly, hasPhone: true, hasEmail: true));
        Assert.Equal(ConsentChannel.Email, JourneyRules.PickChannel(JourneyChannel.Best, none, hasPhone: true, hasEmail: true));
        Assert.Equal(ConsentChannel.Email, JourneyRules.PickChannel(JourneyChannel.Best, all, hasPhone: false, hasEmail: true));
        Assert.Equal(ConsentChannel.Sms, JourneyRules.PickChannel(JourneyChannel.Sms, none, hasPhone: true, hasEmail: true));
    }

    [Fact]
    public void A_29_February_birthday_is_greeted_on_28_February_only_in_other_years()
    {
        var leapling = new DateOnly(2000, 2, 29);
        Assert.True(JourneyRules.IsBirthday(new DateOnly(1985, 12, 15), new DateOnly(2026, 12, 15)));
        Assert.False(JourneyRules.IsBirthday(new DateOnly(1985, 12, 15), new DateOnly(2026, 12, 16)));
        Assert.True(JourneyRules.IsBirthday(leapling, new DateOnly(2027, 2, 28)));
        Assert.False(JourneyRules.IsBirthday(leapling, new DateOnly(2028, 2, 28)));
        Assert.True(JourneyRules.IsBirthday(leapling, new DateOnly(2028, 2, 29)));
    }

    [Fact]
    public void Template_values_follow_the_named_placeholders_in_order()
    {
        Assert.Equal("[\"Olivia\",\"Harbourline Estates\"]", JourneyRules.TemplateValues("first_name, workspace", Olivia));
        Assert.Null(JourneyRules.TemplateValues("", Olivia));
        Assert.Equal("our team", JourneyRules.OwnerName(null));
        Assert.Equal("Ben", JourneyRules.OwnerName("Ben Agent"));
    }

    [Fact]
    public void Step_checks_refuse_bad_waits_placeholders_and_templates()
    {
        Assert.Empty(JourneyRules.CheckStep(0, JourneyAction.Message, JourneyChannel.Best, 60, null, "Hi {first_name}",
            "gd_speed_to_lead", "en_GB", "first_name,workspace"));
        Assert.Contains("steps[0].delayMinutes",
            JourneyRules.CheckStep(0, JourneyAction.Message, JourneyChannel.Sms, JourneyRules.MaxDelayMinutes + 1, null, "Hi", null, null, null).Keys);
        Assert.Contains("steps[1].body",
            JourneyRules.CheckStep(1, JourneyAction.Message, JourneyChannel.Sms, 0, null, "Hi {nickname}", null, null, null).Keys);
        Assert.Contains("steps[0].whatsAppTemplate",
            JourneyRules.CheckStep(0, JourneyAction.Message, JourneyChannel.Email, 0, "Hello", "Hi", "gd_x", "en_GB", null).Keys);
        Assert.Contains("steps[0].templateLanguage",
            JourneyRules.CheckStep(0, JourneyAction.Message, JourneyChannel.WhatsApp, 0, null, "Hi", "gd_x", "English", null).Keys);
        Assert.Contains("steps[0].templateParams",
            JourneyRules.CheckStep(0, JourneyAction.Message, JourneyChannel.WhatsApp, 0, null, "Hi", "gd_x", "en", "first_name,phone").Keys);
    }

    [Fact]
    public void Delays_read_as_plain_words()
    {
        Assert.Equal("Straight away", JourneyRules.DelayLabel(0));
        Assert.Equal("After 2 hours", JourneyRules.DelayLabel(120));
        Assert.Equal("After 3 days", JourneyRules.DelayLabel(3 * 1440));
        Assert.Equal("After 90 minutes", JourneyRules.DelayLabel(90));
    }

    [Fact]
    public void WhatsApp_uses_the_template_only_outside_the_24_hour_window()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(ChannelSender.UseTemplate(null, now));
        Assert.False(ChannelSender.UseTemplate(now.AddHours(-2), now));
        Assert.True(ChannelSender.UseTemplate(now.AddHours(-25), now));
        Assert.Equal(new[] { "Olivia", "Harbourline" }, ChannelSender.ReadParams("[\"Olivia\",\"Harbourline\"]"));
        Assert.Null(ChannelSender.ReadParams("not json"));
    }

    [Fact]
    public void The_dashboard_median_handles_odd_even_and_empty_lists()
    {
        Assert.Null(DashboardEndpoints.Median([]));
        Assert.Equal(20, DashboardEndpoints.Median([30, 10, 20]));
        Assert.Equal(25, DashboardEndpoints.Median([40, 10, 20, 30]));
    }
}
