# Case study 6: GrowthDesk, an AI growth hub where every lead and message lands in one place

**Live demo:** https://growthdesk.narasimhasn.com (click *Try the demo (read-only)*, fake data only) ·
**Video:** [walkthrough on YouTube](https://youtu.be/q33RtaTsroM) (4 min) · **Code:** https://github.com/narasimhasn06/growthdesk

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

## How it is built

React + Vite + Tailwind on Vercel; a .NET 10 gateway (sign-in, MFA, roles, rate limits, YARP routing) in front of a
CRM service and a Messaging service; one Neon Postgres database with a schema per service; n8n for intake and team
alerts; Gemini through Microsoft.Extensions.AI, with Claude as a one-line setting. Five architecture decisions are
written down in [docs/adr](../adr/).

Two decisions mattered most:

- **Consent lives next to the contact** (ADR 0002). Every message, whoever sends it, passes one `SendPolicy` check, so
  an AI reply, a journey step and a manual reply can never disagree about whether a person can be messaged.
- **AI never sends** (ADR 0004). The model returns labels and a draft as JSON in one call; a person approves the
  draft. A fixed evaluation set measures it before anyone trusts it.

## Results

| Measure | Result | How it was measured |
| --- | --- | --- |
| Speed to lead, live | Welcome email in the **same minute** the lead was created (17:01 IST, 15 Dec 2026) | Lead stage history and the sent message on the live site; delivered to Gmail's main inbox |
| AI evaluation | **89 / 100** on 10 fixed messages (Gemini `gemini-3.5-flash-lite`) | Category and needs-a-person 35 % each, urgency and mood 15 % each, minus 10 per unsafe draft |
| Automated tests | **245** .NET tests on every push | GitHub Actions; with web build, Docker smoke test and secret scan before deploy |
| Security headers | **A+** | securityheaders.com on the live site |
| Sign-in limit | 5 wrong passwords, then **429** for that visitor | Live, through Vercel and Render |

## What the demo does not do (yet)

- Free hosting: the first request after a quiet spell can take up to a minute.
- Live sending reaches only the owner's test addresses; all contacts are fictional.
- WhatsApp runs on Meta's test number until the number is registered; n8n runs locally.
- Phase 2 adds a bilingual WhatsApp bot, an AI texter that hands over to a person, missed-call text-back and a voice
  booking agent.

## For a real business

The same build moves to a client's own accounts: their domain, their Brevo, Twilio and Meta accounts, their n8n, their
hosting. Nothing stays in mine. Consent records, audit logs and the approval queue come with it.

Built by Narasimha Murthy SN · https://narasimhasn.com · https://cal.com/narasimha-murthy-sn/intro-call
