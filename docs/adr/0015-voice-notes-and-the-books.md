# ADR 0015: The AI hears the voice notes, but doesn't touch the money

Date: 29 Dec 2026 (Day 32). Status: accepted.

## Context

The same job as in ADR 0014 asks for two more things: a voice note on Telegram that becomes a task, and a weekly finance report from
the accounting system.

## Decision

1. **Saved first, worked on afterwards.** Telegram's webhook only stores the note. A worker fetches, listens, makes the task and answers,
   and saves each result before the next step.
2. **One AI call for text and task.** Gemini takes sound directly, so there is no separate speech service. It gets a calendar, because models
   are poor at working out weekdays. The bot repeats the date it understood.
3. **No approval before the task.** It is the team's own to-do list, the answer comes at once, and a wrong task is deleted in a second.
4. **No AI in the finance report.** Rules count and write it. Checking an AI's sentence for invented figures (ADR 0014) doesn't catch a right
   amount in the wrong place, and here that costs trust.
5. **All or nothing.** A page that fails, or a record without its amount, stops the report.
6. **A key that can only read.** The sample data uses a second key that is never saved.
7. **Managers only,** reading too. The public demo login is a viewer.
8. **Behind interfaces.** `IBooks` and `ITaskBoard` are small; Xero or Trello would be another class.

## Consequences

- Voice notes need Gemini; with Claude as the provider the bot says that it couldn't listen.
- The recording goes to Google. A client has to agree to that.
- One bot, so one workspace for voice notes.
- If the service dies between saving a note as finished and answering, the answer is missed. The task and the page are right.

## Alternatives considered

| Option | Why not |
| --- | --- |
| n8n for the voice notes | The bot's webhook and the consent rules are here already; two receivers for one bot don't work |
| Speech-to-text by ElevenLabs, then an AI call | Two calls, two bills, and the second one no longer hears the pauses |
| Zoho's own scheduled reports | Not on Telegram, and nothing of GrowthDesk to show |
| Storing invoices in GrowthDesk | A second set of books to keep right |
| Xero | Zoho Books has a free plan with an API |
