# GrowthDesk

**One AI growth hub for small businesses:** leads from every source land in one pipeline, every customer message
lands in one inbox, AI labels and drafts replies that a person approves, and journeys follow up within the minute,
always inside consent and texting hours. A bilingual bot, an AI texter and an AI voice receptionist take the first
conversation, then hand it to a person. A team of AI agents, checked by a second model and stopped by one switch, reports to the
owner, and Claude can work in the CRM without being able to send.

**Live demo:** https://growthdesk.narasimhasn.com, then click **Try the demo (read-only)**. All data is fake.

**Case study:** [docs/case-studies/06-growthdesk.md](docs/case-studies/06-growthdesk.md) · **Videos:** [Phase 1 walkthrough](https://youtu.be/q33RtaTsroM) (4 min) · [Phase 2: AI conversations and voice](https://youtu.be/cu-nzI5Ehmw) · [Phase 3: commerce and payments](https://youtu.be/pxSo_b3moHA) · [Phases 4 and 5: AI agents, Claude and handover](https://youtu.be/_1retGxkvm8) · **Changes:** [CHANGELOG](CHANGELOG.md)

Three fictional businesses share the platform:

| Workspace | Business | What it shows |
| --- | --- | --- |
| Harbourline Estates | UK estate agency: sales, lettings, mortgages | Five intake sources, valuation journeys, AI approval queue, AI texter, voice booking agent, call list |
| Falcon Sports Academy | Sports club, Arabic and English | Bilingual WhatsApp and Telegram menu bot, speed-to-lead, trial and renewal reminders |
| Northpaw Treats | Pet-treat brand on a Shopify development store | Orders, stock and recall, wholesale and reps, payments, war room |

> Status: v5.0.0, the plan is complete. Phase 1 (CRM and unified inbox, Days 1–9), Phase 2 (AI conversations and voice, Days 10–16),
> Phase 3 (commerce and payments, Days 17–23), Phase 4 (AI agent team, Python service and MCP, Days 24–32) and
> Phase 5 (content, growth and handover, Days 33–38) are live. Built in public from what 11 Upwork automation and AI job posts ask for.

## What it does

| Area | What you get | Day | Read more |
| --- | --- | --- | --- |
| Sign-in and roles | Admin, manager, seat (sees only their own leads) and read-only viewer; MFA for staff; rate-limited sign-in | 1, 3 | [ADR 0001](docs/adr/0001-architecture.md) |
| CRM core | Several businesses in one system, contacts, leads, configurable pipelines and stages | 3 | |
| Lead intake | Website form, quiz, Zillow-style portal, Meta lead ad and n8n, each with its own key; de-duplication, round-robin routing, CSV import | 4 | [intake](docs/intake.md) |
| Scoring and consent | Hot / warm / cool scores with the reason shown; consent per channel; one STOP stops every channel; texting hours in the contact's time zone | 5 | [scoring and consent](docs/scoring-and-consent.md) |
| Unified inbox | Email (IMAP + Brevo), SMS (Twilio), WhatsApp (Meta Cloud API), Telegram and a website chat widget, one thread per contact; signed webhooks | 6, 7 | [inbox](docs/inbox.md) |
| AI on every message | Category, urgency, mood, thread summary and a suggested reply in the house style; personal data masked before the model; "needs a person" rules; **nothing is sent until a person approves it**; evaluation set with a score | 8 | [AI](docs/ai.md) |
| Journeys | Speed-to-lead, stage-triggered and birthday sequences; every step passes the send check; stops on reply, opt-out or stage move; WhatsApp templates outside the 24-hour window; n8n tells the team | 9 | [journeys](docs/journeys.md) |
| Dashboard | New leads per day, speed to lead, win rate, sources, open leads by stage, inbox and journey health | 9 | |
| Menu bot | WhatsApp and Telegram menu in Arabic and English: register, renew, prices, staff; fixed answers, hands over after two unclear replies | 10 | [bot](docs/bot.md) |
| AI texter | Asks new leads when, budget and area by text, skipping what the form already said; the AI only reads replies, every text is a fixed sentence; prices, legal words or an upset reply go to a person | 11 | [texter](docs/texter.md) |
| Missed-call text-back | Rings the team first, then one text inside texting hours; call log on the contact; team alert | 12 | [calls](docs/calls.md) |
| Voice booking agent | An ElevenLabs AI receptionist says the call is recorded, looks the caller up, books or cancels valuations in GrowthDesk's diary; confirmation text and Telegram alert | 13 | [voice](docs/voice.md) |
| Call summaries and call list | Signed post-call webhook; AI summary, action items, interest, timeframe and a follow-up draft for approval; a prioritised call list every morning by email and Telegram | 14 | [voice](docs/voice.md) |
| Hardening | Rate limits on public routes, AI tokens and cost per call, rules baseline for the evaluation set, Playwright end-to-end tests, weekly ZAP scan | 15 | [hardening](docs/hardening.md) |
| Shopify commerce | Signed order, refund, product and customer webhooks stored once and retried; product and stock sync through the Admin API; low-stock alerts | 17, 18 | [commerce](docs/commerce.md) |
| Lots and recall | Best-before lots, first-expiry-first allocation, trace a lot to its customers, recall notices through the consent check | 19 | [commerce](docs/commerce.md) |
| Wholesale and reps | Wholesale accounts with a learned reorder rhythm; reps with codes, links and QR codes; commissions on goods that follow refunds | 20, 23 | [commerce](docs/commerce.md) |
| AI discount suggestions | Rules find slow stock and expiring lots, the AI writes the pitch, a manager approves, GrowthDesk makes the Shopify code and counts its orders | 21 | [commerce](docs/commerce.md) |
| Payments and access | Razorpay payment links; signed webhooks never applied twice; payment grants access, a full refund revokes it; access provider for Kajabi, Skool or Whop | 22 | [payments](docs/payments.md) |
| Automations | The same flows in n8n, Zapier and Make, with a cost comparison; Automations page with a test send | 23 | [automations](docs/automations.md) |
| Python agents service | FastAPI service behind the same gateway, acting only as the signed-in user; the base for the AI agent team | 24 | [agents](docs/agents.md) |
| Knowledge base | Each workspace's documents, searched by meaning and by words (pgvector); answers name their passages, and one with a figure that isn't in them is held back | 25 | [knowledge](docs/knowledge.md) |
| AI agent team | A LangGraph manager hands a task to triage, research and reporting agents; every action logged with its cost | 26 | [agent team](docs/agent-team.md) |
| Checker | A second model compares every suggested reply, call follow-up and agent text with the evidence; mistakes and promises are held back with the reason | 27 | [checker](docs/checker.md) |
| Autonomy and stop switch | Each agent acts alone, asks first or only reads; one switch stops them all; the team is told when a task fails | 28 | [autonomy](docs/autonomy.md) |
| Improvement loop | Scores from what people did: replies used, and the answers, bookings and sales after them; 51 evaluation cases; no prompt change passes CI without a score before and after | 29 | [improvement](docs/improvement.md) |
| GrowthDesk in Claude | An MCP server with OAuth sign-in: search, notes, stage moves and drafts from Claude; nothing is sent without approval | 30 | [mcp](docs/mcp.md) |
| Executive assistant | A morning briefing for the team (today, who waits, who to call first, yesterday, the shop) and one reminder an hour before every booking or team event; voice notes on Telegram that become Asana tasks; a weekly finance report from Zoho Books | 31–32 | [assistant](docs/assistant.md) |
| Content calendar | A weekly rhythm becomes drafts: captions in English or Arabic and shot-by-shot video scripts; what isn't in the facts about the business is held back; a manager approves, nothing is posted by itself | 33 | [content](docs/content.md) |
| Short clips | The AI chooses moments from a long video's subtitles; hook and caption are checked against what is said; approved clips are cut on the PC with ffmpeg, upright and captioned | 34 | [clips](docs/clips.md) |
| Website check and competitors | What keeps a site from being found, with the proof for each finding and suggested titles; what changed on competitors' pages this week, each point with its quote | 35 | [research](docs/research.md) |
| War room | Failed webhooks with a replay that can't happen twice, pause and resume for every automation, and an incident log that opens by itself and tells the team once | 36 | [war room](docs/war-room.md) |
| Client packs | A discovery questionnaire that leads to a stack comparison with reasons, a monthly cost estimate with the source and date of every price, a handover checklist and a report for the client | 37 | [client packs](docs/client-packs.md) |
| Operations | Alert emails with recipients you manage, error throttling, report-a-problem with screenshot, audit log | 1, 8 | |

## Results so far

- **970 automated .NET tests, 262 Python tests and 30 Playwright end-to-end tests** run on every push, with web lint and
  build, the whole stack in Docker, a secret scan, then a deploy job: six CI jobs in all. OWASP ZAP scans the live site weekly
  (no High findings).
- **AI evaluation: 90 / 100** on a fixed set of ten invented messages (category, needs-a-person, urgency, mood),
  with Gemini `gemini-3.5-flash-lite`, against **75** for the keyword rules alone. Claude is a one-line setting.
- **AI cost of a call summary:** about 760 tokens, under $0.001 a call, recorded on every call.
- **Voice agent, live:** the AI receptionist booked and cancelled a valuation by voice; each call was filed with a summary, action
  items and a follow-up draft waiting for approval.
- **Six agent prompts, 51 evaluation cases:** each prompt has a logged score from 0 to 100, and CI refuses a changed prompt without a new one.
- **Voice note to task, live:** "Remind me to call the surveyor about Marina View on Friday" became one Asana task with the right date.
- **Replay, live:** a sample store delivery that had failed for good was replayed from the war room and applied once.
- **Speed-to-lead on the live site:** a new lead got its welcome email within the minute, sent by Brevo through the
  consent check.
- **securityheaders.com: A+** on the live site; the API answers JSON only with `X-Frame-Options: DENY` and `no-store`.

## Architecture

```
Browser ─▶ Vercel (React + Vite + Tailwind) ── /api/* ─▶ Render (one container)
                                                           gateway  (sign-in, MFA, roles, rate limits, YARP routing)
                                                             ├─▶ CRM service       (workspaces, leads, inbox, consent, AI, journeys)
                                                             ├─▶ Messaging service (Brevo, Twilio, Meta WhatsApp, Telegram, IMAP, alerts)
                                                             └─▶ Agents service, Python (its own container) ─▶ CRM API as the same user
                                                           ▼
                                                         Neon Postgres (one schema per service)
n8n ─▶ intake webhooks and team alerts          Gemini or Claude ◀─ CRM (labels, summaries, suggested replies)
Claude (custom connector) ─▶ /api/mcp ─▶ gateway (OAuth) ─▶ Agents service (MCP tools) ─▶ CRM: reads, notes, stages, drafts
ElevenLabs voice agent ─▶ /api/hooks/voice/* tools and the signed post-call webhook ─▶ CRM (bookings, call summaries)
```

Each service owns its own schema; services talk over internal endpoints with a shared key, never through each other's
tables. Decisions are written down as ADRs:
[0001 architecture](docs/adr/0001-architecture.md) ·
[0002 consent in the CRM](docs/adr/0002-consent-in-crm.md) ·
[0003 inbox and channels](docs/adr/0003-inbox-and-channels.md) ·
[0004 AI replies need approval](docs/adr/0004-ai-replies-need-approval.md) ·
[0005 journeys in the CRM](docs/adr/0005-journeys-in-the-crm.md) ·
[0006 commerce in the CRM](docs/adr/0006-commerce-in-the-crm.md) ·
[0007 Python agents service](docs/adr/0007-python-agents-service.md) ·
[0008 knowledge base in Postgres](docs/adr/0008-knowledge-base-in-postgres.md) ·
[0009 agent team with LangGraph](docs/adr/0009-agent-team-with-langgraph.md) ·
[0010 a second model checks](docs/adr/0010-a-second-model-checks.md) ·
[0011 autonomy and the stop switch](docs/adr/0011-autonomy-and-the-stop-switch.md) ·
[0012 scores and measured prompts](docs/adr/0012-scores-and-measured-prompts.md) ·
[0013 Claude through MCP](docs/adr/0013-claude-through-mcp.md) ·
[0014 The assistant in the CRM](docs/adr/0014-the-assistant-in-the-crm.md) ·
[0015 Voice notes and the books](docs/adr/0015-voice-notes-and-the-books.md) ·
[0016 Content is approved and posted by people](docs/adr/0016-content-is-approved-and-posted-by-people.md) ·
[0017 Clips are chosen here and cut on the PC](docs/adr/0017-clips-are-chosen-here-and-cut-on-the-pc.md) ·
[0018 Code finds, the AI words](docs/adr/0018-code-finds-and-the-ai-words.md) ·
[0019 A pause says what happens to what waits](docs/adr/0019-a-pause-says-what-happens-to-what-waits.md) ·
[0020 Rules compare, and prices have a date](docs/adr/0020-rules-compare-and-prices-have-a-date.md)

**Stack:** ASP.NET Core (.NET 10), EF Core + Npgsql, YARP, Microsoft.Extensions.AI, Serilog, Python (FastAPI, LangGraph, psycopg), pgvector, React + Vite + Tailwind,
Postgres, Docker, n8n, Playwright, GitHub Actions, Render, Vercel, Neon, Cloudflare. Integrations: Gemini and Claude,
Claude through MCP, ElevenLabs (voice agent), Telegram Bot API, WhatsApp Cloud API, Twilio, Brevo, Shopify, Razorpay, Asana, Zoho Books,
Zapier and Make.

## Run it locally

Needs Docker Desktop, .NET 10 SDK and Node 22.

1. Copy `.env.example` to `.env` and set the four required values. For AI labels, summaries and suggested replies, also set
   `AI_PROVIDER` and its key (a free Gemini key works); without one, keyword rules label messages.
2. `docker compose up -d --build` (API at http://localhost:8090, email inbox at http://localhost:8026,
   n8n at http://localhost:5680, a test mailbox on localhost:3025, the chat widget demo at http://localhost:5174/chat-demo.html)
3. `cd web`, `npm ci`, `npm run dev`, then open http://localhost:5174
4. Sign in as admin@growthdesk.test, agent@growthdesk.test or viewer@growthdesk.test with your
   `SEED_DEFAULT_PASSWORD`. Admin and Agent set up an authenticator app on first sign-in.

**Tests:** create a `growthdesk_test` database, set `TEST_DB` to its connection string, then run `dotnet test GrowthDesk.slnx`.
**Python tests:** `docker build --target test --progress plain services/agents` (no Python install needed).
**End-to-end:** `scripts\day15-e2e.ps1` runs the Playwright tests on a throw-away stack and leaves your own stack as it was.

## Deployment

Vercel serves the web app and rewrites `/api/*` to one Render container running the gateway and both services, with
Neon Postgres in the same region. CI deploys to Render only after every check passes. Full setup, environment
variables and DNS: [docs/deploy.md](docs/deploy.md).

## Repository layout

| Folder | What it is |
| --- | --- |
| gateway/ | Sign-in, MFA, roles, rate limits, routing to the services |
| services/crm/ | Workspaces, contacts, leads, pipelines, intake, scoring, consent, the inbox, AI and journeys |
| services/messaging/ | Channels (webhooks, IMAP, Brevo, Twilio, WhatsApp, Telegram), alert emails, problem reports |
| services/agents/ | The Python AI agents service (FastAPI) and the MCP server |
| skills/ | The Claude skill for the MCP server |
| shared/ | Audit log, auth, errors, logging |
| web/ | React + Vite + Tailwind app and the website chat widget |
| n8n/workflows/ | n8n lead-intake, error-handler and journey-alert workflows to import |
| deploy/render/ | The production container (one image, three processes) |
| docs/ | Feature notes, ADRs, deployment, [case study](docs/case-studies/06-growthdesk.md) |

## Known limits

- **Demo only, fake data.** Live sending is off: SMS, WhatsApp and email reach only the owner's test addresses.
- **Cold start:** the API runs on Render's free plan and sleeps when idle; a keep-awake ping runs every 10 minutes,
  but the first request after a sleep can take up to a minute. Neon also sleeps; the connection waits up to 60 seconds.
- **WhatsApp** receives messages on Meta's test number; sending waits until Meta has verified the business.
- **Phone numbers:** the voice receptionist is reached through ElevenLabs' web widget, and missed-call text-back is shown with the inbox
  simulator, until a Twilio number is bought.
- **n8n runs locally.** On the live site, "tell the team" journey steps go to Zapier or Make instead (Day 23).
- **Payments are in Razorpay test mode**, and the Shopify store is a development store: no real money moves.
- **AI is a draft, never the sender.** Every suggested reply waits for a person; the evaluation score is on ten invented
  messages, not real customer data.

## Built by

Narasimha Murthy SN, .NET and automation developer. Portfolio: https://narasimhasn.com ·
Book an intro call: https://cal.com/narasimha-murthy-sn/intro-call · Other builds:
[ClaimsDesk](https://github.com/narasimhasn06/claimsdesk) (AI claims document automation) and
[ServiceDesk](https://github.com/narasimhasn06/servicedesk) (lead-to-payment automation).
