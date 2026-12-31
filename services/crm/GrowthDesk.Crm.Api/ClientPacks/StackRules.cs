namespace GrowthDesk.Crm.Api.ClientPacks;

/// Kind: "for", "against" or "blocks". Question: the answer that it follows from; null when it always holds.
public sealed record StackPoint(string Kind, string Text, string? Question);
/// Verdict: "Fits", "Limits" or "No".
public sealed record StackView(string Key, string Name, string Verdict, IReadOnlyList<StackPoint> Points, Estimate Cost);

/// Day 37: which stack fits this client. Fixed rules, so that each point can be explained in the call; a person decides.
public static class StackRules
{
    /// Without these answers the comparison would only be a guess.
    public static readonly string[] Needed = ["country", "crm", "needs", "runs", "hosting", "keeper"];
    public static List<string> Missing(PackAnswers a) => [.. Needed.Where(k => !a.Has(k))];

    /// Best first: what fits, then what fits with limits, then what is ruled out. In each, more reasons for it, then the lower cost.
    public static List<StackView> Compare(PackAnswers a, AiUnit ai) => [.. CostRules.Stacks.Select(s => One(s, a, ai))
        .OrderBy(s => s.Verdict == "Fits" ? 0 : s.Verdict == "Limits" ? 1 : 2)
        .ThenByDescending(s => s.Points.Count(p => p.Kind == "for") - s.Points.Count(p => p.Kind == "against"))
        .ThenBy(s => s.Cost.AtLeast).ThenBy(s => s.Cost.Total)];

    /// The first one that isn't ruled out, once the needed answers are there.
    public static string? Recommend(PackAnswers a, IReadOnlyList<StackView> ranked) => Missing(a).Count > 0 ? null : ranked.FirstOrDefault(s => s.Verdict != "No")?.Key;

    public static StackView One(string stack, PackAnswers a, AiUnit ai)
    {
        var cost = CostRules.For(stack, a, ai);
        var points = Points(stack, a, cost).ToList();
        return new(stack, CostRules.Name(stack), points.Any(p => p.Kind == "blocks") ? "No" : points.Any(p => p.Kind == "against") ? "Limits" : "Fits", points, cost);
    }

    private static IEnumerable<StackPoint> Points(string stack, PackAnswers a, Estimate cost)
    {
        static StackPoint For(string text, string? q = null) => new("for", text, q);
        static StackPoint Against(string text, string? q = null) => new("against", text, q);
        var mover = CostRules.Movers.Contains(stack);
        var (n8nOwn, own, highLevel) = (stack == CostRules.N8nOwn, stack == CostRules.Own, stack == CostRules.HighLevel);

        if (a.Get("hosting") == "own")
            yield return n8nOwn || own ? For("Runs on servers and accounts that the client controls. Email, text, WhatsApp and AI providers still see what passes through them.", "hosting")
                : new("blocks", "Runs only in the provider's own cloud, and the data has to stay on the client's servers.", "hosting");

        switch (a.Get("crm"))
        {
            case "none" or "replace" when mover: yield return Against("Moves data between tools, but isn't a CRM. One has to be bought beside it.", "crm"); break;
            case "none" or "replace": yield return For("Brings the CRM with it.", "crm"); break;
            case "keep" when mover: yield return For("Works beside the CRM that stays.", "crm"); break;
            case "keep" when highLevel: yield return Against("Is a CRM itself, so there would be two to keep in step.", "crm"); break;
            case "keep": yield return Against("Its own CRM would have to be kept in step with the one that stays.", "crm"); break;
        }

        if (a.Needs("inbox"))
            yield return mover ? Against("Has no inbox for the team.", "needs") : For(own ? "One inbox for email, texts, WhatsApp, Telegram and web chat." : "Two-way texts and email in one place.", "needs");
        if (a.Needs("aireplies") && a.Get("approval") is ("all" or "some"))
            yield return own ? For("AI replies wait for a person's approval; this part is built already.", "approval")
                : mover ? Against("The step where a person approves an AI reply has to be built.", "approval")
                : Against("Not tried out: whether each AI reply can wait for approval.", "approval");

        switch (a.Get("keeper"))
        {
            case "nobody":
                if (n8nOwn) yield return Against("The server needs updates and backups, and nobody is there to do them.", "keeper");
                else if (own) yield return Against("Needs a developer for changes, and nobody is there to make them.", "keeper");
                else yield return For("The provider looks after servers and updates.", "keeper");
                break;
            case "someone":
                if (n8nOwn || own) yield return Against("Needs more technical knowledge than someone who likes tools usually has.", "keeper");
                else yield return For("Can be changed without writing code.", "keeper");
                break;
            case "developer" or "freelancer" when n8nOwn || own: yield return For("There is someone who can look after the server.", "keeper"); break;
        }

        var (runs, tasks, credits) = (a.Number("runs"), CostRules.Tasks(a), CostRules.Credits(a));
        if (n8nOwn && runs > 2500) yield return For("No limit on runs, however much it grows.", "runs");
        if (stack == CostRules.N8nCloud && runs > 10000) yield return Against("More runs than the Pro plan includes.", "runs");
        if (stack == CostRules.Zapier && tasks > 2000) yield return Against("Every action counts, and there are more than the Team plan's 2,000.", "runs");
        if (stack == CostRules.Make && credits > 10000) yield return Against("Every step counts, and there are more than Core's first 10,000.", "runs");
        if (highLevel && a.Number("people") > 5) yield return For("No charge for each person.", "people");

        if (a.Has("budget"))
        {
            var budget = a.Number("budget");
            if (cost.Total > budget) yield return Against($"Costs more than the ${budget:#,0} a month that the client has in mind.", "budget");
            else if (!cost.AtLeast) yield return For($"Stays within ${budget:#,0} a month.", "budget");
        }
        if (own) yield return Against("Takes the longest to build.");
    }
}
