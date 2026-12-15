namespace GrowthDesk.Crm.Api.Intake;

/// One incoming lead in a single shape, whatever sent it: a website form, a quiz, Zillow, a Meta lead ad,
/// n8n or a CSV row. The adapters build it; IntakeService normalises, de-duplicates, routes and saves it.
public sealed record IntakeLead
{
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string? FullName { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public string? Company { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Title { get; init; }
    public decimal? Value { get; init; }
    public string? Pipeline { get; init; }          // pipeline name; else the source's, else the default one
    public string? Stage { get; init; }             // stage name in that pipeline; else its first open stage
    public string? AssignTo { get; init; }          // member email or name (CSV "Assigned To"); else routing decides
    public string? ExternalId { get; init; }        // the sender's id, for retries
    public string? Source { get; init; }            // label shown on the contact and lead; else the channel's
    public bool Spam { get; init; }                 // honeypot field filled in
    // Day 5: consent given on the form. ConsentAll is a general "keep me updated" box (email, SMS and WhatsApp
    // for the addresses they gave); ConsentChannels are channel boxes; ConsentText is the wording they agreed to.
    public bool ConsentAll { get; init; }
    public IReadOnlyList<string> ConsentChannels { get; init; } = [];
    public string? ConsentText { get; init; }
}

/// Who sent it. Channel is the short name in the intake log; DefaultSource is the label on the contact.
public sealed record IntakeChannel(string Channel, string DefaultSource, string AutoTag)
{
    public static readonly IntakeChannel Csv = new("csv", "CSV import", "import");

    public static IntakeChannel For(Data.IntakeKind kind) => kind switch
    {
        Data.IntakeKind.WebForm => new("form", "Website form", "web-form"),
        Data.IntakeKind.Quiz => new("quiz", "Quiz", "quiz"),
        Data.IntakeKind.Zillow => new("zillow", "Zillow", "zillow"),
        Data.IntakeKind.MetaLeadAd => new("meta", "Meta lead ad", "meta-ad"),
        _ => new("api", "API", "api"),
    };
}

/// The answer for one lead. Ids are null when nothing was saved.
public sealed record IntakeResult(long? EventId, string Outcome, string? Reason, Guid? ContactId, Guid? LeadId, string? AssignedTo,
    string? Temperature = null);
