using System.Globalization;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Intake;

/// Reads each sender's payload into IntakeLead. Field names are matched without regard to case, and each
/// field accepts the common spellings (firstName, first_name, "First name"). docs/intake.md shows every shape.
/// Zillow and Meta are simulated: the shapes follow their lead deliveries, but nothing here calls their APIs.
public static class IntakeAdapters
{
    public sealed record Parsed(IReadOnlyList<IntakeLead> Leads, string? Error)
    {
        public static Parsed Fail(string error) => new([], error);
        public static Parsed One(IntakeLead lead) => new([lead], null);
    }

    public static Parsed Parse(IntakeKind kind, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return Parsed.Fail("Send a JSON object.");
        return kind switch
        {
            IntakeKind.Quiz => Parsed.One(Quiz(body)),
            IntakeKind.Zillow => Parsed.One(Zillow(body)),
            IntakeKind.MetaLeadAd => Meta(body),
            IntakeKind.Api => Parsed.One(Form(body, trusted: true)),
            _ => Parsed.One(Form(body, trusted: false)),
        };
    }

    // ---- website form, and the generic API shape n8n uses ----

    private static IntakeLead Form(JsonElement b, bool trusted)
    {
        var tags = new List<string>(Strings(b, "tags", "tag"));
        if (Str(b, "utm_source", "utmSource") is { } utm) tags.Add("utm:" + utm);
        var notes = Join(Str(b, "message", "notes", "comments", "enquiry", "question"),
            Str(b, "utm_campaign", "utmCampaign") is { } campaign ? $"Campaign: {campaign}" : null);
        return new IntakeLead
        {
            FirstName = Str(b, "firstName", "first_name", "first name", "first"),
            LastName = Str(b, "lastName", "last_name", "last name", "last", "surname"),
            FullName = Str(b, "name", "fullName", "full_name", "full name"),
            Email = Str(b, "email", "email_address", "emailAddress", "email address"),
            Phone = Str(b, "phone", "phone_number", "phoneNumber", "phone number", "mobile", "tel"),
            Company = Str(b, "company", "company_name", "companyName"),
            Notes = notes,
            Tags = tags,
            Title = Str(b, "title", "subject"),
            Value = Money(b, "value", "budget", "price"),
            Pipeline = Str(b, "pipeline"),
            Stage = Str(b, "stage"),
            AssignTo = trusted ? Str(b, "assignTo", "assign_to", "assignedTo") : null,
            ExternalId = Str(b, "externalId", "external_id", "submissionId", "submission_id", "id"),
            Source = Str(b, "source", "lead_source", "leadSource"),
            // Honeypot: a field hidden from people that only bots fill in. "_gotcha" is the Formspree name.
            Spam = !trusted && (Str(b, "hp", "_gotcha", "honeypot") is not null),
            ConsentAll = Yes(Str(b, "consent", "marketing_consent", "marketingConsent", "opt_in", "optIn", "subscribe")),
            ConsentChannels = ChannelConsent(name => Str(b, name)),
            ConsentText = Str(b, "consent_text", "consentText", "consent_wording"),
        };
    }

    // ---- consent boxes (Day 5) ----

    private static readonly (string Channel, string[] Names)[] ChannelBoxes =
    [
        ("Email", ["email_consent", "emailConsent", "email_opt_in"]),
        ("Sms", ["sms_consent", "smsConsent", "text_consent", "sms_opt_in"]),
        ("WhatsApp", ["whatsapp_consent", "whatsappConsent", "whatsapp_opt_in"]),
        ("Call", ["call_consent", "callConsent", "phone_consent"]),
    ];

    private static List<string> ChannelConsent(Func<string, string?> read) =>
        ChannelBoxes.Where(box => box.Names.Any(n => Yes(read(n)))).Select(box => box.Channel).ToList();

    /// A ticked box arrives as true, "true", "yes", "on" (HTML checkbox), "1" or "agree".
    internal static bool Yes(string? value) =>
        value is not null && value.Trim().ToLowerInvariant() is "true" or "yes" or "y" or "on" or "1" or "checked" or "agree" or "agreed" or "i agree";

    // ---- quiz or calculator (e.g. "What's my home worth?") ----

    private static IntakeLead Quiz(JsonElement b)
    {
        var lead = Form(b, trusted: false);
        var quiz = Str(b, "quiz", "quizName", "quiz_name", "form") ?? "Quiz";
        var result = Str(b, "result", "outcome", "segment");
        var lines = new List<string>();
        if (result is not null) lines.Add($"Result: {result}");
        if (Str(b, "score") is { } score) lines.Add($"Score: {score}");
        if (Prop(b, "answers") is { } answers)
        {
            if (answers.ValueKind == JsonValueKind.Object)
                foreach (var p in answers.EnumerateObject()) lines.Add($"{p.Name}: {Text(p.Value)}");
            else if (answers.ValueKind == JsonValueKind.Array)
                foreach (var a in answers.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object))
                    lines.Add($"{Str(a, "question", "q", "label")}: {Str(a, "answer", "a", "value")}");
        }
        return lead with
        {
            Title = lead.Title ?? (result is null ? quiz : $"{quiz}: {result}"),
            Notes = Join([.. lines, lead.Notes]),
            Source = lead.Source ?? quiz,
        };
    }

    // ---- Zillow (simulated Premier Agent style lead) ----

    private static IntakeLead Zillow(JsonElement b)
    {
        var contact = Prop(b, "contact") ?? b;
        var property = Prop(b, "property");
        var type = Str(b, "leadType", "lead_type", "type");
        var address = property is { } p ? Str(p, "address", "streetAddress") : null;
        var tags = new List<string>();
        if (type is not null) tags.Add(type.Equals("renter", StringComparison.OrdinalIgnoreCase) ? "tenant" : type);
        return new IntakeLead
        {
            FullName = Str(contact, "name", "fullName"),
            FirstName = Str(contact, "firstName", "first_name"),
            LastName = Str(contact, "lastName", "last_name"),
            Email = Str(contact, "email"),
            Phone = Str(contact, "phone", "phoneNumber"),
            Notes = Join(Str(b, "message"), property is { } pr && Str(pr, "listingId", "zpid") is { } listing ? $"Listing: {listing}" : null),
            Tags = tags,
            Title = $"Zillow {type?.ToLowerInvariant() ?? "lead"}{(address is null ? "" : $": {address}")}",
            Value = property is { } pv ? Money(pv, "price", "listPrice") : null,
            ExternalId = Str(b, "leadId", "lead_id", "id"),
        };
    }

    // ---- Meta (Facebook / Instagram) lead ads ----

    /// Accepts the webhook envelope (object=page, entry[].changes[].value) or a Graph API lead object.
    /// The real webhook carries only leadgen_id; the details come from a Graph API call that needs the
    /// page token (Day 6). For the demo the simulated payload carries field_data inline.
    private static Parsed Meta(JsonElement b)
    {
        var leads = new List<IntakeLead>();
        if (Prop(b, "entry") is { ValueKind: JsonValueKind.Array } entries)
        {
            foreach (var entry in entries.EnumerateArray())
                if (Prop(entry, "changes") is { ValueKind: JsonValueKind.Array } changes)
                    foreach (var change in changes.EnumerateArray())
                        if (Str(change, "field") == "leadgen" && Prop(change, "value") is { } value)
                            leads.Add(MetaLead(value));
            return leads.Count > 0 ? new Parsed(leads, null) : Parsed.Fail("No leadgen changes in the payload.");
        }
        if (Prop(b, "data") is { ValueKind: JsonValueKind.Array } data)
        {
            leads.AddRange(data.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.Object).Select(MetaLead));
            return leads.Count > 0 ? new Parsed(leads, null) : Parsed.Fail("No leads in data.");
        }
        return Parsed.One(MetaLead(b));
    }

    private static IntakeLead MetaLead(JsonElement v)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Prop(v, "field_data") is { ValueKind: JsonValueKind.Array } fd)
            foreach (var f in fd.EnumerateArray())
                if (Str(f, "name") is { } name && Prop(f, "values") is { ValueKind: JsonValueKind.Array } values
                    && values.GetArrayLength() > 0)
                    fields[name] = Text(values[0]);

        string? Take(params string[] names)
        {
            foreach (var n in names)
                if (fields.Remove(n, out var value) && !string.IsNullOrWhiteSpace(value)) return value.Trim();
            return null;
        }

        var consentAll = Yes(Take("consent", "marketing_consent"));
        var consentChannels = ChannelConsent(name => Take(name));
        var lead = new IntakeLead
        {
            ConsentAll = consentAll,
            ConsentChannels = consentChannels,
            FullName = Take("full_name"),
            FirstName = Take("first_name"),
            LastName = Take("last_name"),
            Email = Take("email", "work_email"),
            Phone = Take("phone_number", "phone"),
            Company = Take("company_name"),
            ExternalId = Str(v, "leadgen_id", "id"),
        };
        var form = Str(v, "form_name", "formName") ?? Str(v, "form_id");
        var ad = Str(v, "ad_name", "adName");
        // Whatever is left are the form's own questions: keep them as notes.
        var notes = fields.Select(kv => $"{kv.Key.Replace('_', ' ')}: {kv.Value}").ToList();
        return lead with
        {
            Title = $"Meta lead ad{(form is null ? "" : $": {form}")}",
            Notes = Join([.. notes, ad is null ? null : $"Ad: {ad}"]),
        };
    }

    // ---- JSON helpers ----

    /// The property whose name matches one of <paramref name="names"/>, ignoring case, spaces, - and _.
    internal static JsonElement? Prop(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            var key = Key(name);
            foreach (var p in obj.EnumerateObject())
                if (Key(p.Name) == key && p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    return p.Value;
        }
        return null;
    }

    internal static string? Str(JsonElement obj, params string[] names)
    {
        var v = Prop(obj, names);
        if (v is null) return null;
        var s = Text(v.Value).Trim();
        return s.Length == 0 ? null : s.Length > 2000 ? s[..2000] : s;
    }

    private static IEnumerable<string> Strings(JsonElement obj, params string[] names)
    {
        var v = Prop(obj, names);
        if (v is null) return [];
        return v.Value.ValueKind == JsonValueKind.Array
            ? v.Value.EnumerateArray().Select(Text).Where(s => s.Length > 0).ToList()
            : TagList.Split(Text(v.Value));
    }

    private static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
        JsonValueKind.Array => string.Join(", ", v.EnumerateArray().Select(Text)),
        _ => "",
    };

    /// 425000, "425000", "£425,000" and "$1,250.50" all read as numbers.
    internal static decimal? Money(JsonElement obj, params string[] names)
    {
        var v = Prop(obj, names);
        if (v is null) return null;
        if (v.Value.ValueKind == JsonValueKind.Number && v.Value.TryGetDecimal(out var n)) return n;
        return ParseMoney(Text(v.Value));
    }

    internal static decimal? ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var cleaned = new string(text.Where(c => char.IsAsciiDigit(c) || c == '.').ToArray());
        return decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)
            && d is >= 0 and <= 999_999_999 ? d : null;
    }

    private static string Key(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private static string? Join(params string?[] parts)
    {
        var text = string.Join("\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return text.Length == 0 ? null : text.Length > 2000 ? text[..2000] : text;
    }
}
