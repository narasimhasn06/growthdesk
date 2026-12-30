# ADR 0018: Code finds, the AI words, and every point has its proof

Date: 30 Dec 2026 (Day 35). Status: accepted.

## Context

Job posts ask for an "SEO audit agent" and a "weekly competitor summary". Both read pages that other people wrote, both invite an AI to say
more than it knows, and on Day 34 the checker let small extras pass. The demo is public and its three businesses are invented.

## Decision

1. **Findings and changes come from code.** The AI doesn't say what is wrong with a page or what changed; it writes titles, and picks and words changes.
2. **A point is a quote and a sentence.** The code looks the quote up in the lines of the page and drops the point if it isn't there. This check can't be talked round, unlike a second model.
3. **Text from websites is data.** It stands between tags that it can't close, and the most it could cause is one wrong sentence next to the line it came from.
4. **The reader connects only to public addresses,** checked at the moment of connecting and for every redirect. The server shares a network with the database and the other services.
5. **The demo's competitors are invented,** on `.example` addresses that the code answers itself. A public demo should not publish an AI's sentences about real companies.
6. **In the CRM service, with a worker of its own.** It needs the workspace, the roles, the AI and the checker, which are all there; a slow website must not hold up the content calendar.
7. **An HTML reader of our own,** about 200 lines, instead of a package: a few tags, no scripts, and linear time on hostile pages.

## Consequences

- Pages that need JavaScript look empty. The check says so instead of guessing.
- Rephrasing a line shows as one line gone and one new. The AI usually leaves such changes out.
- The weights high, medium and low are our judgment, written down in one table.

## Alternatives considered

| Option | Why not |
| --- | --- |
| Let the AI read the pages and write the audit | It invents findings, and nobody can check them quickly |
| A headless browser | Too much memory for the free plan, and far more to secure |
| Lighthouse or an SEO service with an API | Useful for speed and rankings, but another key and cost; can be added next to this |
| Real competitors in the demo | Statements about real companies, made by an AI, on a public page |
