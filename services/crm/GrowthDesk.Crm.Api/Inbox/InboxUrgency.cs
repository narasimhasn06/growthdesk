using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Inbox;

public enum InboxUrgency { Low, Normal, High }

/// Day 7: how urgently a conversation needs the team, worked out by rule so the inbox can sort and filter by it.
/// High: they wrote last and are waiting, and either they are a hot lead or the wait passed an hour.
/// Normal: they wrote last and are waiting. Low: the team answered last, the thread is closed, or they opted out.
/// Day 8 adds an AI urgency per message beside this one.
public static class UrgencyRules
{
    public const int HighAfterMinutes = 60;

    public static (InboxUrgency Urgency, string Reason) Of(ConversationStatus status, MessageDirection lastDirection,
        DateTime lastMessageAt, Temperature? hottestOpenLead, bool optedOut, DateTime nowUtc)
    {
        if (status != ConversationStatus.Open) return (InboxUrgency.Low, "Closed");
        if (optedOut) return (InboxUrgency.Low, "Opted out: no replies on any channel");
        if (lastDirection != MessageDirection.In) return (InboxUrgency.Low, "Answered");
        var wait = nowUtc - lastMessageAt;
        var waited = Wait(wait);
        if (hottestOpenLead == Temperature.Hot) return (InboxUrgency.High, $"Hot lead waiting {waited}");
        if (wait >= TimeSpan.FromMinutes(HighAfterMinutes)) return (InboxUrgency.High, $"Waiting {waited} for a reply");
        return (InboxUrgency.Normal, $"Waiting {waited} for a reply");
    }

    /// 0–59 min, then hours up to two days, then days.
    public static string Wait(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalMinutes < 60) return $"{(int)t.TotalMinutes} min";
        if (t.TotalHours < 48) return $"{(int)t.TotalHours} h";
        return $"{(int)t.TotalDays} days";
    }
}
