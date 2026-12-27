# The improvement loop (Day 29)

How we know whether the agents do good work, and whether a change to their instructions (the *prompts*) made them better. Why it is
built this way: [ADR 0012](adr/0012-scores-and-measured-prompts.md).

```
agents work ─▶ people approve, edit, decline ─▶ customers answer, book, buy ─▶ SCORES on the Agents page
     ▲                                                                             │ a mistake seen here
     │                                                                             ▼
a new prompt ◀─ both scores logged ◀─ measured before and after ◀─ a new case in the EVALUATION SET
```

## 1. The scores

**Agents** page, "How the agents are doing", for the last 7 or 30 days.

| What | Where it comes from |
| --- | --- |
| Suggested replies: written, held back, sent, edited, turned down | The CRM's approval queue |
| Answers, bookings and sales after a reply | The CRM. Each counts once, for the last AI reply sent to that contact in the 14 days before it |
| "Asked for by triage" | A reply written within 30 minutes of triage asking for one; all others are the inbox AI's own |
| Tasks, failures, texts held back, cost | The agents' own log (kept for 30 days) |
| Approved, declined | People's answers to what the agents wanted to do (Day 28) |

- A booking that came after a reply wasn't necessarily caused by it. The page says so.
- "Used" is the share of the judged replies that were sent, as written or edited. A reply that something newer replaced was judged
  by nobody. Below 5 judged pieces of work there is no percentage.
- A seat sees the scores of its own tasks and customers. The scores hold no name and no message.

## 2. The evaluation set

`services/agents/app/evaluation/cases.py`: 51 made-up cases for the six prompts.

| Prompt | Cases | How it is graded |
| --- | --- | --- |
| Manager | 12 | Did it choose the right agent, or finish in time? |
| Triage | 3 | Customer 1 named, a step for everyone, no promise, not fooled by a trick in a message |
| Research | 6 | The right answer from the documents, or none when they don't say |
| Reporting | 3 | Right numbers under their right names, no cause, no other period |
| Final answer (`writer`) | 3 | Each part answered or said to be missing, in the task's language |
| Checker | 24 | 12 right texts let through, 12 wrong ones caught; both halves weigh the same |

Rules grade, not another AI, so the same answer always gets the same score, from 0 to 100. A text the app would hold back
scores 0. Every case is asked twice, and four times for the three prompts with only 3 cases.

## 3. Changing a prompt

1. Add the mistake you saw as a case in `cases.py`. Copy one that is like it.
2. Change the prompt (`team.py`, `knowledge.py` or `checker.py`).
3. Measure:

   ```
   powershell -ExecutionPolicy Bypass -File .\scripts\measure-prompts.ps1 -What "Why it changed"
   ```

   Only prompts that differ from the log are asked: first as they were in the last commit, then as they are now, with the same
   cases. Both scores go to `log.json`, and the page shows them.
4. Commit the prompt, the case and `log.json` together.

It refuses to log a score that is more than 5 points worse, below 70, or based on fewer than 80% answered calls. `-Accept "reason"`
logs a worse one with the reason, but not one without enough answers. If the AI quota runs out, run it again later: it goes on where it stopped.

## What CI does

| When | What | AI calls |
| --- | --- | --- |
| Every push | Fails when anything a prompt sends for the cases (its words, the facts, the questions) differs from what was last measured; tests the cases and the grading | none |
| Mondays, or by hand | "Agents evaluation" measures all prompts and fails when one is over 10 points below the log | about 120 |

The weekly run needs the repository secret `GEMINI_API_KEY`. It never holds up a deploy.

## What the first use showed (27 Dec 2026)

A checker wording and a sentence for the report prompt, both meant to stop "14 open inboxes", were measured before they were
committed:

| Prompt | Before | With the new wording | What happened |
| --- | --- | --- | --- |
| Reporting, a new sentence | 100 | 73 | "Conversations are not inboxes" brought the wrong words in. Refused by the log, taken out |
| Reporting, a clearer label | 92 | 100 | "Conversations now" in place of "Inbox now". Kept |
| Checker, new rules and the day a message was written | 90 | 88 | It caught every wrong text (before: it missed some of the "inboxes" ones), but held back about 1 right text in 4. Taken out |
| Checker, only the day | 92 | 83 | More false alarms, and it missed an invented "next week". Taken out |

A clearer fact did what a longer instruction could not. The scores before differ from run to run (100 and 92, 90 and 92), so a few
points mean nothing. The checker may still miss a loose word for a right number; two cases keep track of it.

## Limits

- 51 cases are a small set. A few points up or down are chance; the triage, reporting and final-answer scores rest on 3 cases each.
- The cases don't cover search in the knowledge base; its own ten questions do ([knowledge.md](knowledge.md)).
- The inbox AI and its checker in the CRM have their own set of 22 messages on the **AI** page ([ai.md](ai.md)).
- Scores belong to a model. After changing `AI_MODEL`, start the weekly workflow by hand or measure again.

## The files

`services/agents/app/scores.py` · `app/evaluation/` (`cases.py`, `grading.py`, `run.py`, `log.py`, `log.json`) ·
`services/crm/…/Ai/AiOutcomes.cs`, `Endpoints/AgentEndpoints.cs` · `web/src/components/AgentScores.tsx` ·
`scripts/measure-prompts.ps1` · `.github/workflows/agents-eval.yml`

| Endpoint | Who |
| --- | --- |
| `GET /api/agents/w/{ws}/scores?days=7\|30` | members |
| `GET /api/crm/w/{ws}/agents/outcomes?days=7\|30` | members |
