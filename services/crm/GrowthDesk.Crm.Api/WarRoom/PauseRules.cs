using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Journeys;

namespace GrowthDesk.Crm.Api.WarRoom;

/// What a pause does with what arrives meanwhile. Kept: stored, and applied on resume. Held: people keep their place in the
/// journey. LeftOut: it doesn't happen, and isn't made up later.
public enum PauseKind { Kept, Held, LeftOut }

public sealed record AutomationInfo(string Key, string Name, PauseKind Kind, string Page, string WhilePaused, string OnResume);

/// Day 36: which automations can be paused and what that means, free of the database. Pausing is not switching off: the
/// settings on the other pages stay as they are.
public static class PauseRules
{
    public const string Store = "store", Payments = "payments", Texter = "texter", Bot = "bot", TextBack = "text-back", CallList = "call-list",
        Briefing = "briefing", Reminders = "reminders", Finance = "finance", Rivals = "rivals";
    public const string JourneyPrefix = "journey:";
    public const int MaxReason = 200;

    /// A first message, or a message already written, that would be later than this isn't sent any more.
    public static readonly TimeSpan TooLate = TimeSpan.FromHours(24);

    private const string TeamReads = "The team reads and answers these messages itself.";
    private const string FromNow = "Starts again from now. Nothing is made up later.";

    public static readonly IReadOnlyList<AutomationInfo> Fixed =
    [
        new(Store, "Store webhooks", PauseKind.Kept, "/commerce", "Shopify's deliveries are stored and answered as always, but not applied.", "Applied, oldest first. Nothing is lost."),
        new(Payments, "Payment webhooks", PauseKind.Kept, "/payments", "Razorpay's deliveries are stored and answered as always; nobody gets or loses access.", "Applied, oldest first. Nothing is lost."),
        new(Texter, "AI texter", PauseKind.LeftOut, "/ai", TeamReads, FromNow),
        new(Bot, "Menu bot", PauseKind.LeftOut, "/inbox", TeamReads, FromNow),
        new(TextBack, "Missed-call text-back", PauseKind.LeftOut, "/calls", "Missed calls are filed and the team is told; the caller gets no text.", FromNow),
        new(CallList, "Morning call list", PauseKind.LeftOut, "/calls", "Not sent. The list on the Calls page still works.", FromNow),
        new(Briefing, "Morning briefing", PauseKind.LeftOut, "/assistant", "Not sent.", FromNow),
        new(Reminders, "Event reminders", PauseKind.LeftOut, "/assistant", "Not sent.", "Events that are still ahead are reminded of as usual."),
        new(Finance, "Finance report", PauseKind.LeftOut, "/assistant", "Not sent.", FromNow),
        new(Rivals, "Weekly competitor reading", PauseKind.LeftOut, "/research?tab=rivals", "Not read by itself. A manager can still press Read them now.", "This week's reading is done if it is still missing. Weeks before stay empty."),
    ];

    public static AutomationInfo ForJourney(Journey j) => new(JourneyPrefix + j.Id, $"Journey: {j.Name}", PauseKind.Held, "/journeys",
        "People keep their place and new leads still join, but nothing is sent.",
        "The clock goes on where it stopped. A first message that is more than a day late is left out.");

    public static Guid? JourneyId(string? key) =>
        key is not null && key.StartsWith(JourneyPrefix, StringComparison.Ordinal) && Guid.TryParse(key[JourneyPrefix.Length..], out var id) ? id : null;

    /// Is it switched on in its own settings? hasPayments: the workspace has a Razorpay secret or an offer.
    public static bool IsOn(string key, Workspace ws, bool hasPayments) => key switch
    {
        Store => ws.ShopDomain.Length > 0,
        Payments => hasPayments,
        Texter => ws.TexterEnabled,
        Bot => ws.BotEnabled,
        TextBack => ws.MissedCallEnabled,
        CallList => ws.CallListEnabled,
        Briefing => ws.BriefingEnabled,
        Reminders => ws.RemindersEnabled,
        Finance => ws.FinanceEnabled,
        Rivals => ws.RivalsWeekly,
        _ => false,
    };

    public static bool IsPaused(this Workspace ws, string key) => ws.Paused.Contains(key);

    /// The key of the queue a webhook delivery waits in.
    public static string QueueOf(string source) => source == GrowthDesk.Crm.Api.Payments.PaymentRules.Razorpay ? Payments : Store;

    /// Someone in a paused journey, at the moment it is resumed: the new time of their next step, or null when they are left
    /// out. today and startedOn are days in the workspace's own time zone (for birthdays).
    /// - Joined before the pause: the clock stood still, so the step moves by the length of the pause.
    /// - Joined during the pause: the wait counts from the day they joined, as it would have.
    /// - Nothing was sent to them yet and that first message is over a day late: left out ("Thanks for your enquiry" three days
    ///   later does harm). The same for a birthday that is over.
    public static DateTime? NextAtOnResume(DateTime nextAt, int nextStep, DateTime startedAt, DateTime pausedAt, DateTime now, bool birthday,
        DateOnly startedOn, DateOnly today)
    {
        if (nextStep == 0 && (now - nextAt > TooLate || (birthday && startedOn != today))) return null;
        return startedAt < pausedAt ? nextAt + (now - pausedAt) : nextAt;
    }

    public static string? CheckReason(string? reason) => reason?.Trim() switch
    {
        null or { Length: < 3 } => "Say why in a few words. The team sees it here.",
        { Length: > MaxReason } => $"Use up to {MaxReason} characters.",
        _ => null,
    };
}
