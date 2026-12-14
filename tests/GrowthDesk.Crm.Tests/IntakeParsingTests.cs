using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;

namespace GrowthDesk.Crm.Tests;

/// Day 4 rules that need no database: phone normalising, tag cleaning, CSV reading and payload adapters.
public sealed class IntakeParsingTests
{
    [Theory]
    [InlineData("07700 900101", "GB", "+447700900101")]
    [InlineData("+44 (0)7700 900101", "GB", "+447700900101")]
    [InlineData("447700900101", "GB", "+447700900101")]
    [InlineData("0044 7700 900101", "US", "+447700900101")]
    [InlineData("(202) 555-0141", "US", "+12025550141")]
    [InlineData("1-202-555-0141", "US", "+12025550141")]
    [InlineData("+1 202 555 0141", "GB", "+12025550141")]
    [InlineData("050 123 4567", "AE", "+971501234567")]
    [InlineData("98450 12345", "IN", "+919845012345")]
    public void Phones_become_e164(string raw, string country, string expected) =>
        Assert.Equal(expected, PhoneNumbers.Normalize(raw, country));

    [Theory]
    [InlineData("12345", "GB")]                 // too short
    [InlineData("07700 900101 ext 2", "GB")]    // letters
    [InlineData("07700 900101", "")]            // national number, no country to read it in
    [InlineData("07700 900201", "AE")]          // a UK number is too long for the UAE
    [InlineData("+0 123 456 789", "GB")]        // no country code starts with 0
    [InlineData("  ", "GB")]
    public void Unreadable_phones_are_null(string raw, string country) =>
        Assert.Null(PhoneNumbers.Normalize(raw, country));

    [Fact]
    public void Tags_are_cleaned_deduplicated_and_capped()
    {
        Assert.Equal("first-time-buyer", TagList.Clean("  First Time Buyer "));
        Assert.Equal("utm:google", TagList.Clean("UTM:Google"));
        Assert.Null(TagList.Clean("!!!"));
        Assert.Equal(new[] { "web-form", "buyer", "vip" }, TagList.Merge(["Web Form"], ["buyer", "BUYER", "vip"], null));
        Assert.Equal(TagList.Max, TagList.Merge(Enumerable.Range(0, 30).Select(i => $"t{i}")).Count);
        Assert.Equal(new[] { "buyer", "mortgage", "investor" }, TagList.Split("buyer, mortgage;investor"));
    }

    [Fact]
    public void Csv_reads_quotes_line_breaks_and_a_byte_order_mark()
    {
        var csv = "﻿First Name,Last Name,Notes\r\n\"Reid, Jr\",Thomas,\"Said \"\"call after 6\"\"\nthen hung up\"\r\n\r\nAisha,Rahman,\r\n";
        var t = CsvTable.Parse(csv);
        Assert.Equal(new[] { "First Name", "Last Name", "Notes" }, t.Headers);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("Reid, Jr", t.Rows[0][0]);
        Assert.Equal("Said \"call after 6\"\nthen hung up", t.Rows[0][2]);
        Assert.Equal("", t.Rows[1][2]);
    }

    [Fact]
    public void Csv_with_semicolons_and_a_follow_up_boss_header_maps_columns()
    {
        var csv = "First Name;Last Name;Email 1;Phone 1;Stage;Assigned To;Tags;Background;Favourite Colour\n" +
                  "Lena;Hart;LENA.HART@example.com;07700 900170;Listed;Cara Seat;seller, vip;Wants spring launch;blue\n";
        var mapped = ImportMapping.Read(CsvTable.Parse(csv));
        var lead = Assert.Single(mapped.Leads);
        Assert.Equal("Lena", lead.FirstName);
        Assert.Equal("LENA.HART@example.com", lead.Email);
        Assert.Equal("Listed", lead.Stage);
        Assert.Equal("Cara Seat", lead.AssignTo);
        Assert.Equal(new[] { "seller", "vip" }, lead.Tags);
        Assert.Equal(new[] { "Favourite Colour" }, mapped.IgnoredColumns);
    }

    [Fact]
    public void Csv_without_email_or_phone_column_is_refused()
    {
        var e = Assert.Throws<FormatException>(() => ImportMapping.Read(CsvTable.Parse("Name,City\nAnna,Leeds\n")));
        Assert.Contains("Email", e.Message);
    }

    [Fact]
    public void Meta_webhook_envelope_reads_field_data_and_keeps_extra_answers_as_notes()
    {
        var parsed = IntakeAdapters.Parse(IntakeKind.MetaLeadAd, Json(SamplePayloads.For(IntakeKind.MetaLeadAd)));
        var lead = Assert.Single(parsed.Leads);
        Assert.Equal("Ibrahim Saeed", lead.FullName);
        Assert.Equal("META-DEMO-2001", lead.ExternalId);
        Assert.Contains("when are you looking to sell: Within 6 months", lead.Notes);
        Assert.Equal("Meta lead ad: Spring valuation offer", lead.Title);
    }

    [Fact]
    public void Zillow_lead_reads_contact_property_and_type()
    {
        var lead = Assert.Single(IntakeAdapters.Parse(IntakeKind.Zillow, Json(SamplePayloads.For(IntakeKind.Zillow))).Leads);
        Assert.Equal("maya.collins@example.org", lead.Email);
        Assert.Equal(310000m, lead.Value);
        Assert.Equal(new[] { "Buyer" }, lead.Tags);
        Assert.Equal("Zillow buyer: 48 Quayside, Kingsbridge", lead.Title);
    }

    [Fact]
    public void Form_reads_common_spellings_and_flags_the_honeypot()
    {
        var lead = Assert.Single(IntakeAdapters.Parse(IntakeKind.WebForm,
            Json("""{ "First_Name": "Ana", "Email Address": "ana@example.com", "budget": "£425,000", "_gotcha": "" }""")).Leads);
        Assert.Equal("Ana", lead.FirstName);
        Assert.Equal("ana@example.com", lead.Email);
        Assert.Equal(425000m, lead.Value);
        Assert.False(lead.Spam);   // empty honeypot is fine

        var bot = Assert.Single(IntakeAdapters.Parse(IntakeKind.WebForm, Json("""{ "email": "x@example.com", "_gotcha": "http://spam" }""")).Leads);
        Assert.True(bot.Spam);
        Assert.NotNull(IntakeAdapters.Parse(IntakeKind.WebForm, Json("[1,2]")).Error);
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}
