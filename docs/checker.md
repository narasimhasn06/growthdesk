# The checker (Day 27)

A second AI model compares what the first one wrote with the evidence, before it is used. Why it is built this way:
[ADR 0010](adr/0010-a-second-model-checks.md).

```
customer's message ─▶ first model: labels, summary, reply ─▶ rules (Day 8) ─▶ CHECKER ─▶ approval queue ─▶ a person ─▶ sent
agent team's task  ─▶ triage, research, reporting ─▶ manager's answer ───────▶ CHECKER ─▶ the Agents page
```

## What it looks for

1. Something about the customer or what happened that the evidence doesn't say, or says differently
2. A number, date, time or amount that isn't in the evidence
3. A promise: a result, price, date, discount, refund or availability nobody gave
4. "Booked", "sent" or "called" when nothing shows it
5. Financial, mortgage, legal, medical or veterinary advice, or an admission of fault
6. A needless mention of race, religion, sex, disability, family status or nationality
7. Replies: a limit set in the workspace's house style. Agents: a cause for a number that the numbers don't give

It gets the evidence and the texts only, with names, emails, phone numbers and links masked. It answers with the exact
words and one sentence of why. A complaint about words that aren't in the text is thrown away.

## What happens to a mistake

| Where | What | Instead |
| --- | --- | --- |
| Inbox | the suggested reply | It never reaches the queue. The thread goes to a person: "AI draft held back: …". It stays under **AI assistant › Show recent decisions** as Held back |
| Inbox | the reason a person is needed | The rule's own reason |
| Inbox | the summary | No summary |
| Voice calls | the follow-up | The rules' plain wording waits for approval, with a note |
| Agents | the answer, or an agent's text | The facts, with a note. An answer made from a held-back text isn't shown either |
| Agents | a next step, or an inbox label | The rule's own step; the label without its words |

The checker never rewrites a text, and a person still approves every reply.

## When it can't look

- The checker's model is over its quota, busy, too slow or gone, or its answer can't be read (Day 29): the main model checks in a
  fresh conversation. The draft and the log
  name the model that did it.
- That fails too, or the hourly cap is reached: the text is used and marked **Not checked**. One rule stays: an inbox reply
  with a figure that isn't in the conversation is held back.
- Messages that need neither a reply nor a person, texts written by rules, and drafts from before Day 27 aren't checked.

## Settings

| Setting | What |
| --- | --- |
| `AI_CHECKER_MODEL` (`.env` and the agents service), `Ai__CheckerModel` (CRM) | Empty = `gemini-3.1-flash-lite` or `claude-sonnet-5-6`, with the same provider and key. `off` = no checker |

The checker is asked to think only a little (`thinkingLevel: LOW`) and gets 10 seconds. A bigger model can be set here, but
on 26 Dec `gemini-3.6-flash` needed 6 to 53 seconds for one short text (ADR 0010). `gemini-3.1-flash-lite` usually answers in
1 to 5 seconds, but in the tests that day it was too slow or busy in up to 1 check in 3; the main model did those. A check is
one more AI call and counts towards the same hourly caps; every call's tokens, cost and time are logged.

The CRM's rules were measured on 26 Dec with both models, on 7 right and 7 wrong inbox texts, twice each. Every wrong text was
caught (28 of 28) and one of the 27 right ones that got an answer was reported by mistake. For each objection the checker names
the rule that is broken; an objection with rule 0 is dropped. Earlier wordings reported "angry" and "formal complaint" in
every complaint, so measure again after changing a word.
The agents' rules have the same shape but do less well (26 Dec, 7 right and 7 wrong agent texts, twice each):

| Model | Wrong texts caught | Right texts let through | No answer |
| --- | --- | --- | --- |
| `gemini-3.1-flash-lite` | 12 of 12 | 8 of 11 | 5 of 28 |
| `gemini-3.5-flash-lite` | 11 of 13 | 10 of 14 | 1 of 28 |

Four of the seven false alarms were on one sentence with "respectively", which the agents may no longer write. The two misses
were an invented "next week". So an agent answer is held back too often rather than too seldom; the page then shows the facts.

The agents' checker may miss a loose word for a right number ("14 open inboxes" for 14 open conversations): on Day 29 a rule against
that held back 1 right text in 4 and was taken out again. Telling it the day each message was written didn't help either. Its 24 cases and scores are in the evaluation set ([improvement.md](improvement.md)).

Google will switch `gemini-3.1-flash-lite` off on 7 May 2027. From then on the main model checks until another checker is set.

## Also new: a busy model is tried again

All the CRM's AI calls now try a model that answers 503 or 529 again after 1 and 3 seconds (`BusyRetryHandler`), as the
Python agents do. Before, one busy moment meant keyword labels. A 429 is our own quota and isn't tried again.

## Limits

- It is a model too: it can miss a mistake, or report a sentence that was fine. That is why a person still approves.
- Triage shows it only the customer's last message, so it can't judge a label that rests on an earlier one.
- 14 made-up texts are a small measure for the CRM's rules. The agents' rules have 24 cases since Day 29.

## The files

`services/crm/GrowthDesk.Crm.Api/Ai/DraftChecker.cs`, `Ai/MessageAiService.cs`, `Calls/VoiceCallService.cs` ·
`services/agents/app/checker.py`, `app/team.py`, `app/migrations/003_checker.sql` · `web/src/components/DraftCheck.tsx`
