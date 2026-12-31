# Client packs (Day 37)

The page **Client packs** takes one client from the first call to the handover. The answers to the questionnaire drive everything else.
Why it is built this way: [ADR 0020](adr/0020-rules-compare-and-prices-have-a-date.md).

| Tab | What it does |
| --- | --- |
| Questions | 28 questions in six groups, each with the reason for asking. Saved by itself, a second after the last change |
| Comparison | Six stacks, best first, with what speaks for and against each one. You choose, with a reason |
| Costs | The monthly cost of each stack, line by line, and where each price was read. Your hours and your price as a one-off |
| Handover | What has to be handed over to this client, ticked with a note, a name and a date |
| Report | All of it for the client, to print or save as PDF |

To send before the call: the blank [questionnaire](client-packs/discovery-questionnaire.md). The whole
[checklist](client-packs/handover-checklist.md) is there on paper too. What is known about GoHighLevel: [comparison](client-packs/gohighlevel.md).

## 1. How the comparison works

- Fixed rules, no AI. Each point follows from an answer, or always holds.
- **Ruled out** means that one answer makes it impossible. Today that is only "the data may only be on servers and accounts we control".
- **Fits with limits** means that at least one point speaks against it.
- The order: verdict, then the points for it minus those against it, then the cost.
- Nothing is recommended until country, CRM, needs, monthly events, place of the data and caretaker are known.

## 2. How the costs are worked out

| Part | Rule |
| --- | --- |
| Zapier | events × actions = tasks |
| Make | events × (actions + 1) = credits, because the trigger counts |
| n8n | one run for each event, however many actions |
| Texts | one part of 160 characters for each message; a longer text costs more |
| WhatsApp | by country and kind; the first 1,000 replies a month are free |
| AI for messages | the average of the AI call summaries logged in this workspace, once there are five; before that $0.001, an assumed upper figure |
| Own build | one server, a database that is always on at 0.25 CU with 5 GB, and paid web hosting |

A price that isn't in the price book is **not known**, and the total then says **from**. It is never guessed. Taxes aren't included.

**Renewing the prices:** `ClientPacks/PriceBook.cs`. Open each source, correct the price, set the date. The Costs tab warns when the oldest price is
over 90 days old. The WhatsApp prices are second-hand, because Meta publishes them as files; check Meta's list before quoting one.

## 3. What isn't in it

- No passwords or keys: a text that looks like one is refused. The check knows common patterns, not every key.
- No public form. Someone who works in the workspace fills it in.
- No building time from GrowthDesk. The hours are your own estimate.

## 4. Who may do what

| | Manager | Seat | Viewer |
| --- | --- | --- | --- |
| Read | yes | yes | yes |
| Fill in, choose, tick | yes | yes | no |
| Delete | yes | no | no |

Claude's connector can only read. If two people change the same pack, the second one is told and loads it again.

## 5. The files

| File | What it does |
| --- | --- |
| `ClientPacks/PackQuestions.cs` | The questions, checking an answer, noticing a key |
| `ClientPacks/PriceBook.cs`, `CostRules.cs` | The prices with source and date, and the sums |
| `ClientPacks/StackRules.cs`, `HandoverRules.cs` | The comparison and the checklist |
| `ClientPacks/ClientPackModel.cs`, `ClientPackSeeder.cs` | The tables `client_packs` and `client_pack_ticks`, and one invented client in each demo business |
| `Endpoints/ClientPackEndpoints.cs` | `/api/crm/w/{ws}/client-packs…` |
| `web/src/pages/ClientPack*.tsx`, `components/packs/` | The pages |

A new question or checklist item also goes into the two blank papers; a test compares them.
