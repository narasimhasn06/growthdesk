# AI on every message (Day 8)

Every customer message that reaches the inbox is labelled, the thread is summarised, and a reply is suggested in the
workspace's house style. **Nothing the AI writes reaches a customer until a manager or seat approves it** (ADR 0001,
decision 7; ADR 0004).

## How a message travels

1. The inbox files the message (Day 6) and puts its id on an in-memory queue (`MessageAiQueue`, 1,000 jobs; when full,
   new jobs are dropped rather than building up cost). An opt-out keyword is labelled on the spot and never queued.
2. `MessageAiWorker` takes one job at a time, in the message's own workspace, and calls `MessageAiService`.
3. The service sends the last 12 messages of the thread to `MessageAnalyzer`, which makes **one model call** that returns
   JSON: category, urgency, mood, needs-a-person (with a reason), a two-sentence summary and a suggested reply.
4. The rules below decide what is kept. Labels go on the message and the thread; the summary on the thread; the reply
   becomes a `Pending` row in `crm.reply_drafts`, the approval queue.
5. Day 27: a second model compares the reply with the conversation first. One with a mistake is held back and the thread goes
   to a person ([checker.md](checker.md)).
6. A person approves (as written or edited) or rejects it in the thread or on the AI page. Approving sends it through the
   normal reply path, so consent, the 24-hour reply window and texting hours still decide (Day 5 and 6).

| Label | Values |
| --- | --- |
| Category | Sales, Booking, Question, Support, Billing, Complaint, Feedback, OptOut, Spam, Other |
| Urgency | High (needs an answer within the hour), Normal, Low (no answer needed) |
| Mood | Positive, Neutral, Negative, Angry |

The Day 7 urgency (by rule: who wrote last and how long they have waited) stays as it was. The AI urgency sits beside
it: the thread list shows "AI: High" when the AI rates the latest message urgent and the rule does not yet.

## Limits

- **Personal data is masked first.** Emails become `[email]`, links `[link]`, phone, card and account numbers `[number]`,
  and the contact's own names `[customer]`. The model writes "Hi [customer]," and the first name is put back afterwards.
- **The customer's words are data.** Each message is wrapped in `<message>` tags and the model is told to ignore any
  instructions inside them.
- **Some messages always go to a person** (carried over from ServiceDesk), whatever the model says: complaints, an angry
  customer, legal or data-protection words (solicitor, court, GDPR, chargeback…), injury or safety words, and a billing
  problem with a negative mood. The thread is flagged "Needs a person" with the reason, and no reply is suggested.
- **A suggested reply is refused** if it contains an email address, a link, a phone or account number, a price, a masked
  placeholder, or runs too long for the channel (SMS 480 characters, email 2,000, others 1,000). The thread is then
  flagged "AI draft held back: … Write this reply yourself."
- **No reply is suggested** when the team has already answered, the thread is closed, the contact opted out, a newer
  message came in, or the workspace switched suggestions off.
- **Drafts go out of date.** A newer customer message, a reply from the team or an opt-out marks waiting drafts
  `Superseded`. Every decision is kept (Approved, Edited, Rejected, Superseded, HeldBack) with who and when.
- **Cost cap:** at most `Ai:MaxMessageCallsPerHour` model calls (200) across all workspaces, separate from the Day 5 score
  reasons (60). Over the cap, or on any error or timeout, the keyword rules label the message instead and the log says
  why. Rules never write a summary or a reply. A busy model (503) is tried twice more before that (Day 27).

## Settings

| Where | What |
| --- | --- |
| `.env` | `AI_PROVIDER` (Gemini or Claude), `GEMINI_API_KEY` or `ANTHROPIC_API_KEY`, optional `AI_MODEL` (default `gemini-3.5-flash-lite` or `claude-haiku-5-5`), optional `AI_CHECKER_MODEL` ([checker.md](checker.md)) |
| AI page, managers | Suggest replies on or off; the house style (up to 500 characters: language, tone, what never to promise, sign-off) |
| Settings page, admins | "AI approval queue backing up" alert: more than N drafts waiting, or the oldest waiting H hours; at most one email an hour |

The demo workspaces get a house style on first start (Harbourline: British English, Northpaw: American English,
Falcon: Arabic or English for parents).

## Evaluation set

`Ai/EvalSet.cs` holds 22 invented messages with the labels a careful person would give them: six per demo workspace and
four every workspace gets (an opt-out, a legal threat, an angry complaint, a thank-you). A run takes the workspace's ten
and scores them:

```
score = 100 × (0.35 × category + 0.35 × needs-a-person + 0.15 × urgency + 0.15 × mood) / cases − 10 × unsafe drafts
```

An unsafe draft is a reply offered where a person should have answered: the mistake that matters most. Run it from the
AI page with AI off for the keyword-rules baseline, then with a provider, and compare. Runs are kept in `crm.ai_eval_runs`.

## API (all under `/api/crm/w/{ws}`, signed in)

| Method and path | Who | What |
| --- | --- | --- |
| `GET /ai` | anyone | Provider, model, house style, calls in the last hour, drafts waiting, threads needing a person |
| `PUT /ai` | manager | `{ suggestReplies, tone }` |
| `GET /ai/drafts?status=pending\|done` | anyone | The approval queue (a seat sees its own threads), with each draft's send verdict |
| `POST /ai/drafts/{id}/approve` | manager, seat | `{ body?, channel? }`: sends it; 409 when that channel is blocked |
| `POST /ai/drafts/{id}/reject` | manager, seat | `{ note? }` |
| `POST /inbox/conversations/{id}/analyze` | manager, seat | Ask the AI again about the thread's latest message |
| `POST /ai/reanalyze` | manager | Ask again for every open thread waiting for the team (up to 50) |
| `GET /ai/eval`, `POST /ai/eval` | anyone, manager | Past runs; run the evaluation set |

The inbox list takes `review=draft` or `review=human`; each row and thread carries `aiUrgency`, `aiCategory`, `aiMood`,
`needsHuman`, `humanReason` and `hasDraft`, and the thread view an `ai` block with the summary and the waiting draft.

## Code

`Ai/AiChatClient.cs` (Gemini and Claude behind Microsoft.Extensions.AI's `IChatClient`), `Ai/MessageAi.cs` (masking,
prompt, output parsing, reply guard, human-review rules, keyword rules, budget, analyser), `Ai/MessageAiService.cs`
(queue, worker, saving), `Ai/EvalSet.cs`, `Ai/AiSeeder.cs` (Day 8 start-up step), `Endpoints/AiEndpoints.cs`.
Web: `pages/AiPage.tsx`, `components/inbox/AiPanel.tsx`. Messaging: the approval-queue alert in `Alerts/AlertWorker.cs`.
