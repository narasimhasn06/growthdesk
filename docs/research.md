# Research: website check and competitors

GrowthDesk reads public web pages for two jobs: what keeps a website from being found, and what changed at the competitors this week. It
changes nothing on any website. Why it is built this way: [ADR 0018](adr/0018-code-finds-and-the-ai-words.md).

```
website ─▶ robots.txt ─▶ up to 10 pages ─▶ fixed checks ─▶ FINDINGS, each with its page and proof ─▶ AI: titles and descriptions ─▶ rules, checker
competitor pages ─▶ robots.txt ─▶ lines ─▶ compared with an earlier week ─▶ CHANGES ─▶ AI: points with a quote ─▶ quote looked up, rules, checker ─▶ SUMMARY
```

## 1. Website check

A manager adds a website (up to 5 for each workspace). GrowthDesk reads its home page and then the pages that the home page and the sitemap link
to, 10 at most, and lists what it found as high, medium or low. There is no score: a number out of 100 would be made up.

| Weight | Findings |
| --- | --- |
| High | no https; robots.txt keeps Google away; noindex; a page that fails; a home page that isn't there |
| Medium | a link to a missing page; no title, description or main heading; the same title or description on several pages; no viewport for phones; a canonical link to another page; under 30 words |
| Low | a title over 60 or under 15 characters; a description over 160 or under 50; several main headings; images without alt text; no language; under 100 words; an answer after more than 3 seconds; no sitemap, structured data or og:title on the home page |

The lengths are the usual ones at which search results cut a text, not a rule of a search engine. The next check marks each finding as **New** or **Still
there** and lists what is **fixed**; a page that wasn't read again proves nothing and isn't in that list. **Set aside** keeps a finding out of the counts, in later checks too. The last 12 checks are kept.

For up to 5 pages with a poor title or description the AI writes new ones from the first 1,500 characters of that page. One that brings a
figure, a promise or a link the page doesn't have, or that the checker objects to, is shown with “Don't use it as it is” and the reason.

## 2. Competitors

Up to 10 competitors, each with one to three pages. **Read them now** reads them at once; **Every Monday from 7am** (off at first) does it once a week in
the workspace's own time zone, or as soon as the service is awake after that. A summary belongs to a week; reading again in the same week replaces it.

- Each page becomes lines of text. Lines that came or went since the last reading of an **earlier week** are the changes; a line that only moved isn't one.
- The AI gets only those lines (on a first reading, the first 40 lines) and gives points: the exact words of a line, and one sentence.
- **The code looks the quote up.** If it stands on no line, the point is dropped. Whether it is new or gone also comes from the code, not from the AI.
- The sentence may have no figure that isn't in that line. Then the second model checks it. What is left out is counted in a note.
- All changed lines are under **Every line that changed**, so nothing is lost when a point is dropped, or when AI is off.
- A page that can't be read is named with the reason, and its last good reading stays for next time. Readings and summaries are kept for 26 weeks.

## 3. The invented websites of the demo

The three businesses are invented, so their competitors are too. Their addresses end in `.example`, which can never be a real website, and
`Research/DemoSites.cs` makes the pages without a network. Their offers change each week through five versions. The start-up step
stores what they said the week before, so that the first summary has something to compare. Harbourline's own invented website has mistakes on purpose.
The page marks all of them “Invented for the demo”. Real websites go through the same steps.

## 4. How it reads

- It says who it is (`GrowthDeskBot/1.0`), sends no cookies, waits 0.7 seconds between pages (`Research:PauseMs`) and keeps to robots.txt. A robots.txt that answers 5xx means: stay away.
- One page at a time, 20 seconds and 2 MB at most, five redirects at most. Links with a `?` and files such as PDFs are left out.
- A real website can be checked again after two minutes.
- **Only the public web.** Other ports, IP addresses, names such as `localhost` and the names of our own containers are refused. The check is made
  again for every redirect, and the connection goes only to an address that was found public right before, so a name that changes its address gains nothing.
- **Scripts are not run.** A page that builds its text in the browser looks empty here, and the finding says so.
- What a page says is data for the AI, between tags that it can't close.

## 5. Who may do what, and what it costs

Members read. Managers add, check, set aside, remove, and switch Monday on. Claude's connector can only read.

A website check takes one or two AI calls and one or two for each suggestion; a summary takes two to four. They count against the hourly cap
`Ai:MaxMessageCallsPerHour`. The page shows the writer's cost; the checker's isn't in it. No customer data goes to the AI.

## Endpoints and files

| Endpoint (`/api/crm/w/{ws}/research/…`) | Who |
| --- | --- |
| `GET sites`, `GET sites/{id}`, `GET rivals?week=` | members |
| `POST sites`, `DELETE sites/{id}`, `POST sites/{id}/check`, `POST sites/{id}/aside` | managers |
| `POST rivals`, `PUT rivals/{id}`, `DELETE rivals/{id}`, `POST rivals/read`, `PUT rivals/weekly` | managers |

In `services/crm/GrowthDesk.Crm.Api/Research`: `PageReader.cs` (network and addresses), `HtmlPage.cs`, `RobotsTxt.cs`, `SeoRules.cs` (the checks and
the crawler), `RivalRules.cs`, `ResearchWriter.cs` (prompts), `SeoService.cs`, `RivalService.cs`, `ResearchWorker.cs` (`Research:PollSeconds`, 60).

## Good to know

- Links to other websites are not checked: many of them turn robots away, and that would look like a broken link.
- It doesn't know a page's place in Google, its visitors or its backlinks. Those need Search Console or a paid service.
- A page with a date or a counter in its text shows a change every week.
- The two new prompts are not in the evaluation set of Day 29.
