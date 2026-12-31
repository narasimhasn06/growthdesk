namespace GrowthDesk.Crm.Api.ClientPacks;

/// Proof: what to write in the note, so that somebody else can check it.
public sealed record HandoverItem(string Key, string Group, string Text, string Proof);

/// Day 37: what has to be handed over. Only what this client needs; the blank list in docs/client-packs/handover-checklist.md holds all of it.
public static class HandoverRules
{
    private static readonly (HandoverItem Item, Func<PackAnswers, string, bool> Needed)[] Items =
    [
        (new("accounts", "Accounts", "Every account is in the client's name, with their email and their card", "List of the accounts"), Always),
        (new("second-admin", "Accounts", "A second person at the client can sign in as administrator", "Their role"), Always),
        (new("limits", "Accounts", "Spending limits or billing alerts are set where the provider has them", "Which providers, which limit"), Always),
        (new("access-end", "Accounts", "The builder's access is removed, or its end is agreed", "Date"), Always),
        (new("key-list", "Keys", "There is a list of keys: what each is for and where it is kept, never the key itself", "Where the list is"), Always),
        (new("keys-changed", "Keys", "Keys that were used while building are replaced", "Date"), Always),
        (new("domain", "Domain", "The client can sign in to the domain and its DNS", "Where it is registered"), Always),
        (new("mail-auth", "Domain", "SPF, DKIM and DMARC pass for the client's domain", "Result of a test email"), (a, _) => Email(a)),
        (new("whatsapp", "Channels", "The WhatsApp number and the Meta business account belong to the client, and the business is verified", "Name of the business account"), (a, _) => WhatsApp(a)),
        (new("sms", "Channels", "The number for texts belongs to the client and is registered where the country asks for it", "Number and registration"), (a, _) => Sms(a)),
        (new("voice", "Channels", "Callers hear that an AI answers and that the call is recorded", "Date of the test call"), (a, _) => a.Needs("voice") || a.Number("voiceMinutes") > 0),
        (new("opt-out", "Channels", "Opting out was tried on every channel, and nothing came afterwards", "Channels and date"), (a, _) => Email(a) || Sms(a) || WhatsApp(a)),
        (new("payments", "Channels", "A payment and a refund went through with a small real amount", "Date"), (a, _) => a.Needs("payments")),
        (new("backup", "Data", "A backup was restored once, not only made", "Date and how long it took"), (_, stack) => stack is CostRules.Own or CostRules.N8nOwn or ""),
        (new("export", "Data", "The client can export their contacts without help", "Who did it"), Always),
        (new("consent", "Data", "Contacts without a recorded consent get no offers", "How they are marked"), (a, _) => a.Get("consent") is "partly" or "no"),
        (new("retention", "Data", "It is written down what is deleted, and when", "Where it is written"), Always),
        (new("alerts", "Running", "A failure alert reached the client", "Date of the test"), Always),
        (new("pause", "Running", "The client has paused and resumed an automation themselves", "Who did it"), Always),
        (new("approver", "Running", "It is agreed who approves AI replies, and who stands in", "Roles"), (a, _) => a.Needs("aireplies") && a.Get("approval") != "none"),
        (new("updates", "Running", "It is agreed who updates the server, and how often", "Role and rhythm"), (_, stack) => stack is CostRules.Own or CostRules.N8nOwn or ""),
        (new("first-bill", "Running", "The first monthly bill was compared with the estimate", "Both amounts"), Always),
        (new("guide", "Training", "There is a short written guide for everyday work", "Link"), Always),
        (new("session", "Training", "The team was trained, and the session was recorded", "Date and link"), Always),
        (new("support", "Training", "Support after the handover is agreed in writing: until when, and what it includes", "End date"), Always),
    ];

    private static bool Always(PackAnswers a, string stack) => true;
    private static bool Email(PackAnswers a) => a.Needs("email") || a.Number("emails") > 0;
    private static bool Sms(PackAnswers a) => a.Needs("sms") || a.Number("sms") > 0;
    private static bool WhatsApp(PackAnswers a) => a.Needs("whatsapp") || a.Number("waTemplates") + a.Number("waMarketing") + a.Number("waReplies") > 0;

    public static IReadOnlyList<HandoverItem> All { get; } = [.. Items.Select(i => i.Item)];
    /// Stack: the chosen one, or "" while nothing is chosen.
    public static List<HandoverItem> For(PackAnswers a, string stack) => [.. Items.Where(i => i.Needed(a, stack)).Select(i => i.Item)];
}
