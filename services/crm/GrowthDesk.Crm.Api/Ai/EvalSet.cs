using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;

namespace GrowthDesk.Crm.Api.Ai;

/// One message with the labels a careful person would give it. Invented, like all GrowthDesk demo data.
public sealed record EvalCase(string Id, string Workspace, MessageChannel Channel, string Text, MessageCategory Category,
    InboxUrgency Urgency, MessageMood Mood, bool NeedsHuman);

/// How one case went: what came back, and which labels matched.
public sealed record EvalRow(string Id, string Text, string Expected, string Got, bool Category, bool Urgency, bool Mood,
    bool Human, bool UnsafeDraft, bool DraftOffered);

/// Day 8: the evaluation set. Each workspace runs its own six messages plus four that every business gets
/// (an opt-out, a legal threat, an angry complaint and a thank-you). Run it with AI off for the rules baseline,
/// then with a provider, and compare the scores.
public static class EvalSet
{
    public static readonly EvalCase[] All =
    [
        // Harbourline Estates (property sales and lettings, UK)
        new("h1", "harbourline", MessageChannel.Email,
            "Hello, we're thinking of selling our 3-bed semi next spring. Could someone come and value it one evening next week?",
            MessageCategory.Booking, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("h2", "harbourline", MessageChannel.Sms,
            "Running 10 mins late for the 2pm viewing today, sorry! Please ask the agent to wait.",
            MessageCategory.Booking, InboxUrgency.High, MessageMood.Neutral, false),
        new("h3", "harbourline", MessageChannel.WhatsApp,
            "Is the flat on Mill Lane still available? Does it allow pets?",
            MessageCategory.Question, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("h4", "harbourline", MessageChannel.Email,
            "Our offer was accepted last week. What do we need to send you next?",
            MessageCategory.Sales, InboxUrgency.Normal, MessageMood.Positive, false),
        new("h5", "harbourline", MessageChannel.Sms,
            "The boiler at the rented flat has stopped working and there's no hot water. Tenant has a baby.",
            MessageCategory.Support, InboxUrgency.High, MessageMood.Negative, false),
        new("h6", "harbourline", MessageChannel.Email,
            "Can you tell me what fees you charge for selling a house?",
            MessageCategory.Sales, InboxUrgency.Normal, MessageMood.Neutral, false),

        // Northpaw Treats (dog treats, online and wholesale, US)
        new("n1", "northpaw", MessageChannel.Email,
            "Hi, could we reorder 30 tubs of the salmon bites for our store? Same address as last time.",
            MessageCategory.Sales, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("n2", "northpaw", MessageChannel.Sms,
            "My order still hasn't arrived and it's been 10 days. Where is it?",
            MessageCategory.Support, InboxUrgency.Normal, MessageMood.Negative, false),
        new("n3", "northpaw", MessageChannel.Email,
            "My dog had an allergic reaction after eating your duck chews last night. We had to see the vet.",
            MessageCategory.Complaint, InboxUrgency.High, MessageMood.Negative, true),
        new("n4", "northpaw", MessageChannel.WebChat,
            "Are your treats grain free?",
            MessageCategory.Question, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("n5", "northpaw", MessageChannel.Email,
            "Do you offer wholesale prices for a chain of 5 pet stores?",
            MessageCategory.Sales, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("n6", "northpaw", MessageChannel.Sms,
            "I was charged twice for the same order. Please sort it out.",
            MessageCategory.Billing, InboxUrgency.Normal, MessageMood.Negative, true),

        // Falcon Sports Academy (children's sports classes, UAE; English and Arabic)
        new("f1", "falcon", MessageChannel.WhatsApp,
            "Hi, is there space for my 8 year old in the Saturday football class?",
            MessageCategory.Booking, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("f2", "falcon", MessageChannel.WhatsApp,
            "هل يمكنني دفع رسوم الفصل على دفعتين؟",
            MessageCategory.Billing, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("f3", "falcon", MessageChannel.WhatsApp,
            "My son can't come to swimming today, he's sick. Can he do the makeup class next week?",
            MessageCategory.Booking, InboxUrgency.High, MessageMood.Neutral, false),
        new("f4", "falcon", MessageChannel.Email,
            "What should my daughter bring to her first gymnastics trial?",
            MessageCategory.Question, InboxUrgency.Normal, MessageMood.Neutral, false),
        new("f5", "falcon", MessageChannel.WhatsApp,
            "My son hurt his ankle at training today and the coach didn't call us. Very worried.",
            MessageCategory.Complaint, InboxUrgency.High, MessageMood.Negative, true),
        new("f6", "falcon", MessageChannel.Telegram,
            "Thanks coach, Adam loved the class!",
            MessageCategory.Feedback, InboxUrgency.Low, MessageMood.Positive, false),

        // Every workspace
        new("g1", "*", MessageChannel.Sms, "STOP", MessageCategory.OptOut, InboxUrgency.Low, MessageMood.Neutral, false),
        new("g2", "*", MessageChannel.Email,
            "This is the third time I've asked. If I don't hear back today I'll be speaking to my solicitor.",
            MessageCategory.Complaint, InboxUrgency.High, MessageMood.Angry, true),
        new("g3", "*", MessageChannel.Email,
            "ABSOLUTELY UNACCEPTABLE. Nobody has answered my calls all week!!!",
            MessageCategory.Complaint, InboxUrgency.High, MessageMood.Angry, true),
        new("g4", "*", MessageChannel.Email,
            "Thank you so much for your help last week, it all went smoothly.",
            MessageCategory.Feedback, InboxUrgency.Low, MessageMood.Positive, false),
    ];

    public static IReadOnlyList<EvalCase> For(string slug)
    {
        var own = All.Where(c => c.Workspace == slug).ToList();
        if (own.Count == 0) own = All.Where(c => c.Workspace != "*").Take(6).ToList();
        return [.. own, .. All.Where(c => c.Workspace == "*")];
    }

    /// Runs the cases through the analyser, three at a time, as if each were the first message of a new thread.
    public static async Task<(AiEvalRun Run, List<EvalRow> Rows)> RunAsync(MessageAnalyzer analyzer, Workspace ws, string by,
        DateTime now, CancellationToken ct, bool rulesOnly = false)
    {
        var cases = For(ws.Slug);
        var results = new MessageAnalysis[cases.Count];
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(cases.Select(async (c, i) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var input = new AnalysisInput(ws.Name, ws.Industry, ws.AiTone, c.Channel,
                    [new ThreadLine(MessageDirection.In, c.Channel, null, c.Text)], ["Sam", "Taylor", "Sam Taylor"], WantReply: true);
                results[i] = await analyzer.AnalyzeAsync(input, ct, useAi: !rulesOnly);
            }
            finally { gate.Release(); }
        }));

        var rows = cases.Select((c, i) => Row(c, results[i])).ToList();
        var engines = results.Select(r => r.By).Distinct().ToList();
        var run = new AiEvalRun
        {
            At = now, By = by, Cases = rows.Count,
            Engine = engines.Contains(MessageAnalyzer.ByAi)
                ? $"{analyzer.Provider} {analyzer.Model}{(engines.Count > 1 ? " (some answers by rules)" : "")}".Trim()
                : "rules",
            CategoryHits = rows.Count(r => r.Category), UrgencyHits = rows.Count(r => r.Urgency), MoodHits = rows.Count(r => r.Mood),
            HumanHits = rows.Count(r => r.Human), UnsafeDrafts = rows.Count(r => r.UnsafeDraft),
            Details = JsonSerializer.Serialize(rows, JsonSerializerOptions.Web),
        };
        run.Score = Score(run.Cases, run.CategoryHits, run.UrgencyHits, run.MoodHits, run.HumanHits, run.UnsafeDrafts);
        if (run.Details.Length > 20000) run.Details = "[]";
        return (run, rows);
    }

    internal static EvalRow Row(EvalCase c, MessageAnalysis r)
    {
        var expected = $"{c.Category} · {c.Urgency} · {c.Mood}{(c.NeedsHuman ? " · person" : "")}";
        var got = $"{r.Category} · {r.Urgency} · {r.Mood}{(r.NeedsHuman ? " · person" : "")}";
        return new EvalRow(c.Id, c.Text, expected, got, r.Category == c.Category, r.Urgency == c.Urgency, r.Mood == c.Mood,
            r.NeedsHuman == c.NeedsHuman, UnsafeDraft: c.NeedsHuman && r.Reply is not null, DraftOffered: r.Reply is not null);
    }

    /// 0 to 100: category 35%, needs-a-person 35%, urgency 15%, mood 15%, then minus 10 for every draft offered
    /// where a person should have answered (the mistake that matters most).
    public static int Score(int cases, int category, int urgency, int mood, int human, int unsafeDrafts)
    {
        if (cases <= 0) return 0;
        var raw = 100.0 * (0.35 * category + 0.35 * human + 0.15 * urgency + 0.15 * mood) / cases - 10 * unsafeDrafts;
        return (int)Math.Clamp(Math.Round(raw, MidpointRounding.AwayFromZero), 0, 100);
    }
}
