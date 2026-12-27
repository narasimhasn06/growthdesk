# ADR 0012: Scores from what people did, and no prompt change without a measurement

Date: 27 Dec 2026 (Day 29). Status: accepted.

## Context

The jobs behind this project ask for agents that improve, scored on replies, bookings and sales. Until now a prompt was changed when
one run looked wrong, and measured, if at all, with a throw-away script (the checker, ADR 0010).

## Decision

1. **Scores count what people did**: replies sent, edited or turned down, actions approved or declined, and the answers, bookings
   and sales that followed. No AI grades another AI's work.
2. A customer's answer, booking or sale is **credited once**, to the last AI reply sent to that contact in the 14 days before it.
   The page says that this is no proof of cause, and shows no percentage below 5 judged replies.
3. **The CRM does the crediting**, because it has the messages, bookings and leads. It hands over dates and counts, no names.
4. A fixed **evaluation set** for all six prompts, graded by rules through the app's own checks.
5. **CI asks no AI.** Each prompt has a fingerprint of everything it sends for the cases. The newest entry in `log.json` must
   carry it, so a changed prompt can't be merged without its score before and after.
6. "Before" is **the last commit's code** run on today's cases, not a number from an earlier day: models change, and so do cases.
7. A weekly run with the real model finds what no commit shows.

## Consequences

- A prompt can't be hot-fixed while the AI quota is used up. The stop switch and `AI_CHECKER_MODEL` don't depend on it.
- Changing a label in the numbers, or a case, asks for a new measurement too. That is meant: it changes what the model reads.
- Whoever changes a prompt could write a false score into `log.json`; the weekly run would show it.
- With demo data the booking and sales scores are small. They prove the counting, not the agents.

## Alternatives considered

| Option | Why not |
| --- | --- |
| Ask the real model in every CI run | Free quotas and busy models would turn CI red without a mistake in the code, and hold up deploys |
| An AI that grades the answers | Its own mistakes would be in every score, and each measurement would cost twice |
| Credit every AI reply in the thread | One booking would count three times |
| Compare with customers who got no AI reply | The right way to prove a cause, but it needs far more customers than a demo has |
| Agents that rewrite their own prompts | Nobody would have approved the new instructions; a person changes them, with the scores in hand |
| A hosted evaluation service | One more account and a copy of the prompts elsewhere, for 51 cases |
