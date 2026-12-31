# ADR 0020: Rules compare the stacks, and every price has a date

Date: 31 Dec 2026 (Day 37). Status: accepted.

## Context

Clients who start with a paid discovery want to know which tools fit, what they cost each month, and what they own at the end. An answer has to hold
in the call, when the client asks why. Tool prices change several times a year.

## Decision

1. **Fixed rules compare, not the AI.** The same answers always give the same result, and each reason names the answer behind it.
2. **A person chooses,** also against the rules, and writes the reason. It stands in the report.
3. **Each price has its source and the day it was read,** in code, where a change can be reviewed. After 90 days the page says that they are old.
4. **An unknown price stays unknown.** The line says so, and the total says "from".
5. **The comparison and the costs are worked out on every reading,** not stored. A corrected price is right in every pack at once.
6. **The pack is filled in by the team;** the client gets a PDF or the blank questionnaire.
7. **The checklist holds where a key is, never the key.** Text that looks like a key is refused.

## Consequences

- A report printed in January can differ from the same pack in March. The PDF that was sent is the record.
- Somebody has to renew the prices by hand.
- Rules see only what is asked. A special wish of a client goes into the reason for the choice.
- The rules know six stacks. Another one needs code.

## Alternatives considered

| Option | Why not |
| --- | --- |
| The AI recommends a stack | Another answer on another day, and invented prices |
| Reading the price pages automatically | They are built differently, change often, and a wrong number looks right |
| A public form for clients | Spam protection and strangers' data, for a few clients a month |
| Documents only | The sums would be done by hand each time |
