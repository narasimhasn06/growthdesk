# ADR 0010: A second model checks what the first one wrote

Date: 26 Dec 2026 (Day 27). Status: accepted.

## Context

The rules so far catch a wrong figure, a link or a price. They can't catch wrong words. On Day 26 a customer wrote that
nobody had called her back; the inbox AI's label turned that into "missed calls", and the agents repeated it. The jobs behind
this project ask for numbers and compliance to be checked before anything reaches a client.

## Decision

1. A **second model** of the same provider compares each text with the evidence. It sees no prompt or reasoning of
   the first model, so it doesn't inherit its reading of the case.
2. It may only **point at words**. The quoted words must stand in the text, and code decides what happens: hold back, use
   the rule's wording, or show the facts. It never rewrites, because a rewrite would need checking again.
3. The check happens **at the source**: in the CRM before a draft joins the approval queue, and once at the end of an agent
   run for everything the agents wrote.
4. An inbox label is **not evidence**. The checker is told that another AI wrote it.
5. **If it can't look, the text is marked "Not checked"** and used. A person approves every reply anyway, and stopping all
   suggestions whenever a model is busy would cost more than it saves.
6. Only messages with a suggested reply or an AI-written reason for needing a person are checked, to keep the cost down.

## Consequences

- One more AI call for those messages and for each agent run, and a few seconds more before a draft appears.
- Held-back drafts are kept with the reason, which gives Day 29's evaluation set real cases.
- The rules stand twice, in C# and in Python, because the two services have their own prompts.

## Alternatives considered

| Option | Why not |
| --- | --- |
| Ask the same model to check itself in the same conversation | It tends to defend what it wrote. It is only the fallback, in a fresh conversation |
| The CRM calls the Python checker | The inbox works without a signed-in user, and the agents service only acts for one |
| A model from another provider | A second key and bill. The chosen model is a setting, but only within the same provider for now |
| A bigger model as the checker | It was the first choice. On 26 Dec `gemini-3.6-flash` was right each time it answered (13 of 13), but took 6 to 53 seconds and sometimes gave no answer; `gemini-3.8-flash` answered once in 8 calls. A check that often falls back to the writer is no second opinion |
| Block every unchecked draft | See point 5 |
| Let the checker correct the text | Nobody would have checked the correction |
