# Case study 6: GrowthDesk, an AI growth hub where every lead, message and call lands in one place

**Live demo:** https://growthdesk.narasimhasn.com (click *Try the demo (read-only)*, fake data only) ·
**Videos:** [Phase 1 walkthrough](https://youtu.be/q33RtaTsroM) (4 min) · [Phase 2: AI conversations and voice](https://youtu.be/cu-nzI5Ehmw) · [Phase 3: commerce and payments](https://youtu.be/pxSo_b3moHA) · [Phases 4 and 5: AI agents, Claude and handover](https://youtu.be/_1retGxkvm8) · **Code:** https://github.com/narasimhasn06/growthdesk

## The problem

Eleven Upwork job posts for AI and automation work (December 2026) described the same small-business pain from
different angles: an estate agent juggling Loop CRM, WhatsApp, email and Facebook; a sports club wanting a bilingual
WhatsApp bot; a realtor and an e-commerce brand wanting one CRM with AI on top. Under the details they asked for
five things:

1. Capture every lead, from every form, portal and ad, in one pipeline.
2. Keep every conversation in one inbox instead of five apps.
3. Use AI to triage and draft, without letting it speak for the business on its own.
4. Follow up fast, and keep following up by stage.
5. Stay inside consent rules (UK GDPR, PECR, WhatsApp opt-in) without thinking about it.

Four of them went further and asked for the first conversation to be handled for them: a WhatsApp bot in Arabic and
English, an AI that texts new leads, a call that never goes unanswered, and an AI receptionist that books appointments.

## What I built (Phase 1, Days 1–9)

GrowthDesk runs three fictional businesses on one platform: **Harbourline Estates** (UK property), **Falcon Sports
Academy** (Arabic and English) and **Northpaw Treats** (Shopify pet treats).

| Need | What GrowthDesk does |
| --- | --- |
| Capture every lead | Five intake sources (website form, valuation quiz, property portal, Meta lead ad, n8n), each with its own key; same email or phone merges into one contact; round-robin routing; CSV import |
| Know who to call first | Hot / warm / cool score from up to 30 rules per business, with the reasons shown on every card |
| One inbox | Email (IMAP in, Brevo out), SMS (Twilio), WhatsApp (Meta Cloud API), Telegram and a website chat widget; one thread per contact; signed webhooks |
| AI that helps | Category, urgency, mood, a thread summary and a suggested reply in the house style; personal data masked first; complaints, legal and safety words always go to a person; **nothing is sent until someone approves it** |
| Fast follow-up | Journeys started by a new lead, a stage move or a birthday: speed-to-lead, pre- and post-valuation, review requests, trial and renewal reminders; they stop on a reply, an opt-out or a stage move |
| Consent | Consent per channel; one STOP stops every channel; texting hours in the contact's own time zone; every send (manual, AI or journey) goes through the same check |
| Running it | Roles (admin, manager, seat that sees only their own leads, read-only viewer), MFA, alert emails, report-a-problem, audit log, dashboard v1 |

## What I added (Phase 2, Days 10–16)

| Need | What GrowthDesk does |
| --- | --- |
| A bot that answers at once | WhatsApp and Telegram menu in Arabic and English (register, renew, prices, staff) for Falcon; fixed answers, so it never invents anything; two unclear replies hand the chat to a person |
| Qualify leads without a person | The AI texter asks new leads when, budget and area by text, skipping what the form already said. **The AI only reads the replies**: every text it sends is a fixed sentence, so it can't promise a price or follow instructions hidden in a reply. Prices, legal or safety words and upset replies go straight to the team |
| No missed calls | Missed-call text-back: ring the team first, then one text inside texting hours, a call log on the contact and a team alert |
| An AI receptionist | An ElevenLabs voice agent says the call is recorded, looks the caller up, offers free valuation times from GrowthDesk's diary, and books or cancels; the caller gets a confirmation text and the team a Telegram alert |
| Nothing lost after a call | A signed post-call webhook files every call with an AI summary, action items, interest, timeframe and a follow-up draft that waits for approval; a prioritised call list goes out every morning |
| Safe to put in front of customers | Rate limits on every public route, AI tokens and cost recorded per call, Playwright end-to-end tests in CI, a weekly OWASP ZAP scan |

## What I added (Phase 3, Days 17–23)

| Need | What GrowthDesk does |
| --- | --- |
| Orders and stock in one place | Shopify's signed webhooks are stored once, answered at once and applied by a worker that retries and keeps a dead-letter list; products and stock sync through the Admin API |
| Food safety | Lots with best-before dates, first-expiry-first allocation, and a recall that finds every customer who got a lot and tells them through the consent check |
| Trade customers and reps | Wholesale accounts that learn their reorder rhythm; reps with codes, links and QR codes; commissions on goods only, which follow refunds and never change once paid |
| Clear old stock without guessing | Rules pick slow stock, expiring lots and falling sales; the AI writes the pitch; **a manager approves before any code exists**; GrowthDesk makes the Shopify discount and counts what it sold |
| Sell access, not just goods | Razorpay payment links; a paid link grants access, a full refund revokes it, a failed attempt grants nothing; each payment applied once, however often Razorpay retries |
| Any automation platform | The same flows in n8n, Zapier and Make, with what each costs at the demo's volume |

## What I added (Phase 4, Days 24–32)

| Need | What GrowthDesk does |
| --- | --- |
| AI that does a job, not only a reply | A LangGraph manager hands a task to triage, research and reporting agents and writes one answer; research answers only from the business's own documents and names the passage |
| Know that the AI is right | **A second model checks every text** against the evidence; an invented number or a promise is held back with the reason, and the facts are shown instead |
| Stay in charge | Each agent acts alone, asks first or only reads; one switch stops them all; every step is logged with its tokens and cost; no agent can write to a customer |
| Know that it gets better | 51 made-up cases score the six prompts; CI refuses a changed prompt without a logged score before and after |
| Use the CRM from Claude | An MCP server with seven tools. Claude signs in as the user, for one workspace; it can search, note, move a lead and draft. **It can't send** |
| Less admin for the owner | A morning briefing by Telegram and email, a reminder before every event, voice notes that become Asana tasks, a weekly finance report from Zoho Books |

## What I added (Phase 5, Days 33–38)

| Need | What GrowthDesk does |
| --- | --- |
| Posts every week | A content calendar in English and Arabic; what isn't in the facts about the business is held back; a manager approves and a person posts |
| More from one video | The AI picks moments from the subtitles; a script cuts upright clips whose camera follows the voice |
| Be found, and know the competition | A website check with the proof for each finding; a weekly summary of what changed on competitors' pages, each point with its quote |
| Know what is broken | A war room: failed webhooks with a replay that can't happen twice, pause and resume for every automation, an incident log that opens by itself |
| A clean start and end with a client | Client packs: 28 questions, six stacks compared by fixed rules, the monthly cost with the source and date of every price, a handover checklist, a report as PDF |

## How it is built

React + Vite + Tailwind on Vercel; a .NET 10 gateway (sign-in, MFA, roles, rate limits, YARP routing) in front of a
CRM service, a Messaging service and a Python agents service (FastAPI, LangGraph, the MCP server); one Neon Postgres
database with a schema per service, and pgvector for the document search; n8n, Zapier or Make for intake and team alerts;
Gemini through Microsoft.Extensions.AI, with Claude as a one-line setting. Twenty architecture decisions are written down
in [docs/adr](../adr/).

Five decisions mattered most:

- **Consent lives next to the contact** (ADR 0002). Every message, whoever sends it, passes one `SendPolicy` check, so
  an AI reply, a journey step and a manual reply can never disagree about whether a person can be messaged.
- **AI never sends** (ADR 0004). The model returns labels and a draft as JSON in one call; a person approves the
  draft. A fixed evaluation set measures it before anyone trusts it.
- **The AI reads, fixed text speaks** (Phase 2). The texter and the bot send only sentences written in advance; the
  model's job is to understand replies. Call follow-ups are drafts in the same approval queue as message replies.
- **Limits live in the code, not in the prompt** (ADR 0011, 0013). Agents and Claude have no way to send a message: the CRM
  refuses it, whatever a model was told or tricked into. Moving a lead can start a follow-up journey, so Claude has to ask first.
- **Code finds, the AI words** (ADR 0018, 0020). Counts, prices, quotes and comparisons come from fixed rules that can be
  checked; the AI only puts them into sentences.

## Results

| Measure | Result | How it was measured |
| --- | --- | --- |
| Speed to lead, live | Welcome email in the **same minute** the lead was created (17:01 IST, 15 Dec 2026) | Lead stage history and the sent message on the live site; delivered to Gmail's main inbox |
| AI evaluation | **90 / 100** with Gemini `gemini-3.5-flash-lite`, against **75** for the keyword rules alone | 10 fixed messages; category and needs-a-person 35 % each, urgency and mood 15 % each, minus 10 per unsafe draft |
| Voice agent, live | The AI receptionist **booked and cancelled** a valuation by voice; every call filed with a summary and a follow-up draft | Bookings page, Calls page and Telegram alerts on the live site, 16–17 Dec 2026 |
| AI cost per call | About **760 tokens, under $0.001** for a call summary | Token counts returned by Gemini, at list price, recorded on each call |
| Commerce, live | A Shopify order using the AI-suggested code SAVE-MINIMAL was counted with its discount | Shopify development store and the Discounts tab, 20 Dec 2026 |
| Payments, live | A Razorpay test payment **granted access**; its full refund **revoked** it | Razorpay test mode and the Payments page, 20 Dec 2026 |
| Agent prompts | Six prompts scored on **51** made-up cases, with every change logged | The evaluation set of Day 29; its limits are in [docs/improvement.md](../improvement.md) |
| Morning briefing, live | Arrived **by itself** at its hour, once, by Telegram and email | Assistant page on the live site, 29 and 31 Dec 2026 |
| Voice note to task, live | "Remind me to call the surveyor about Marina View on Friday" became **one Asana task** due that Friday | Telegram, Asana and the Assistant page, 29 Dec 2026 |
| Replay, live | A sample store delivery that had failed for good was replayed and **applied once** | War room of Northpaw Treats, 31 Dec 2026 |
| Automated tests | **970** .NET tests, **262** Python tests and **30** Playwright end-to-end tests on every push | GitHub Actions; with web build, the stack in Docker and a secret scan before deploy |
| Security scan | OWASP ZAP baseline: **no High findings** | Weekly GitHub Actions run against the live site and API |
| Security headers | **A+** | securityheaders.com on the live site |
| Rate limits | Sign-in: 5 a minute; public forms and webhooks: 60 a minute, then **429** for that visitor | Live, through Vercel and Render |

## What the demo does not do (yet)

- Free hosting: the first request after a quiet spell can take up to a minute.
- Live sending reaches only the owner's test addresses; all contacts are fictional.
- WhatsApp receives messages on Meta's test number; sending waits until Meta has verified the business. n8n runs locally, Zapier or Make on the live site.
- GrowthDesk posts nothing to social media itself, and clips are cut on a PC. The books are a Zoho Books test organisation.
- GoHighLevel is compared from its public pages; it was not tried out.
- Payments are in Razorpay test mode and the store is a Shopify development store.
- The voice receptionist is reached through ElevenLabs' web widget, and missed-call text-back is shown with the inbox simulator, until
  a Twilio number is bought.

## For a real business

The same build moves to a client's own accounts: their domain, their Brevo, Twilio and Meta accounts, their n8n, their
hosting. Nothing stays in mine. Consent records, audit logs and the approval queue come with it.

Built by Narasimha Murthy SN · https://narasimhasn.com · https://cal.com/narasimha-murthy-sn/intro-call
