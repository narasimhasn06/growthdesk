namespace GrowthDesk.Crm.Api.Research;

/// Day 35: robots.txt as RFC 9309 has it: the groups that name the robot, else those for everyone; the longest rule that fits wins, and
/// "allow" wins a draw.
public sealed class RobotsTxt
{
    private readonly List<(HashSet<string> Agents, List<(bool Allow, string Path)> Rules)> _groups = [];
    public List<string> Sitemaps { get; } = [];

    public static RobotsTxt Parse(string text)
    {
        var robots = new RobotsTxt();
        var named = false;   // the line before was a user-agent line, so another one belongs to the same group
        foreach (var raw in text.Split('\n').Take(5000))
        {
            var line = raw.Split('#', 2)[0];
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var (key, value) = (line[..colon].Trim().ToLowerInvariant(), line[(colon + 1)..].Trim());
            switch (key)
            {
                case "user-agent":
                    if (!named) robots._groups.Add(([], []));
                    robots._groups[^1].Agents.Add(value.ToLowerInvariant());
                    named = true;
                    break;
                case "allow" or "disallow":
                    named = false;
                    if (robots._groups.Count > 0 && value.Length > 0) robots._groups[^1].Rules.Add((key == "allow", value));
                    break;
                case "sitemap": robots.Sitemaps.Add(value); break;
            }
        }
        return robots;
    }

    public bool Allows(string agent, string path) => RuleFor(agent, path) is not { Allow: false };

    /// The rule that decides, for the proof; null when none fits.
    public (bool Allow, string Path)? RuleFor(string agent, string path)
    {
        var mine = _groups.Where(g => g.Agents.Contains(agent.ToLowerInvariant())).ToList();
        if (mine.Count == 0) mine = _groups.Where(g => g.Agents.Contains("*")).ToList();
        (bool Allow, string Path)? best = null;
        foreach (var rule in mine.SelectMany(g => g.Rules).Where(r => Fits(r.Path, path)))
            if (best is not { } b || rule.Path.Length > b.Path.Length || rule.Path.Length == b.Path.Length && rule.Allow) best = rule;
        return best;
    }

    /// * is anything, $ at the end is the end. Goes back only to the last star, so a hostile rule can't make it slow.
    private static bool Fits(string rule, string path)
    {
        var toEnd = rule.EndsWith('$');
        if (toEnd) rule = rule[..^1];
        else rule += '*';
        int r = 0, p = 0, star = -1, back = 0;
        while (p < path.Length)
        {
            if (r < rule.Length && rule[r] == '*') { star = r++; back = p; }
            else if (r < rule.Length && rule[r] == path[p]) { r++; p++; }
            else if (star >= 0) { r = star + 1; p = ++back; }
            else return false;
        }
        while (r < rule.Length && rule[r] == '*') r++;
        return r == rule.Length;
    }
}
