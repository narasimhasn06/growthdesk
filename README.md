# GrowthDesk

**One AI growth hub for small businesses:** leads from every source land in one pipeline, every customer message
lands in one inbox, AI labels and drafts replies that a person approves, and journeys follow up within the minute,
always inside consent and texting hours.

**Live demo:** https://growthdesk.narasimhasn.com, then click **Try the demo (read-only)**. All data is fake.

**Case study:** [docs/case-studies/06-growthdesk.md](docs/case-studies/06-growthdesk.md) · **Walkthrough video:** [https://youtu.be/q33RtaTsroM](https://youtu.be/q33RtaTsroM) (4 min)

Three fictional businesses share the platform:

| Workspace | Business | What it shows |
| --- | --- | --- |
| Harbourline Estates | UK estate agency: sales, lettings, mortgages | Five intake sources, valuation journeys, AI approval queue |
| Falcon Sports Academy | Sports club, Arabic and English | Bilingual WhatsApp speed-to-lead, trial and renewal reminders |
| Northpaw Treats | Pet-treat brand on a Shopify development store | Commerce events (Phase 3) |

> Status: Phase 1 (Days 1–9) live. Phase 2 (WhatsApp bot, AI texter, voice booking agent) is next.
> Built in public from what 11 Upwork automation and AI job posts ask for.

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
| Operations | Alert emails with recipients you manage, error throttling, report-a-problem with screenshot, audit log | 1, 8 | |

## Results so far

- **245 automated tests** (.NET) run on every push, with web lint and build, a Docker smoke test through the gateway,
  a secret scan, then a deploy job: five CI jobs in all.
- **AI evaluation: 89 / 100** on a fixed set of ten invented messages (category, needs-a-person, urgency, mood),
  with Gemini `gemini-3.5-flash-lite`. Claude is a one-line setting.
- **Speed-to-lead on the live site:** a new lead got its welcome email within the minute, sent by Brevo through the
  consent check.
- **securityheaders.com: A+** on the live site; the API answers JSON only with `X-Frame-Options: DENY` and `no-store`.

## Architecture

```
Browser ─▶ Vercel (React + Vite + Tailwind) ── /api/* ─▶ Render (one container)
                                                           gateway  (sign-in, MFA, roles, rate limits, YARP routing)
                                                             ├─▶ CRM service       (workspaces, leads, inbox, consent, AI, journeys)
                                                             └─▶ Messaging service (Brevo, Twilio, Meta WhatsApp, Telegram, IMAP, alerts)
                                                           ▼
                                                         Neon Postgres (one schema per service)
n8n ─▶ intake webhooks and team alerts          Gemini or Claude ◀─ CRM (labels, summaries, suggested replies)
```

Each service owns its own schema; services talk over internal endpoints with a shared key, never through each other's
tables. Decisions are written down as ADRs:
[0001 architecture](docs/adr/0001-architecture.md) ·
[0002 consent in the CRM](docs/adr/0002-consent-in-crm.md) ·
[0003 inbox and channels](docs/adr/0003-inbox-and-channels.md) ·
[0004 AI replies need approval](docs/adr/0004-ai-replies-need-approval.md) ·
[0005 journeys in the CRM](docs/adr/0005-journeys-in-the-crm.md)

**Stack:** ASP.NET Core (.NET 10), EF Core + Npgsql, YARP, Microsoft.Extensions.AI, Serilog, React + Vite + Tailwind,
Postgres, Docker, n8n, GitHub Actions, Render, Vercel, Neon, Cloudflare.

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
| shared/ | Audit log, auth, errors, logging |
| web/ | React + Vite + Tailwind app and the website chat widget |
| n8n/workflows/ | n8n lead-intake, error-handler and journey-alert workflows to import |
| deploy/render/ | The production container (one image, three processes) |
| docs/ | Feature notes, ADRs, deployment, [case study](docs/case-studies/06-growthdesk.md) |

## Known limits

- **Demo only, fake data.** Live sending is off: SMS, WhatsApp and email reach only the owner's test addresses.
- **Cold start:** the API runs on Render's free plan and sleeps when idle; a keep-awake ping runs every 10 minutes,
  but the first request after a sleep can take up to a minute. Neon also sleeps; the connection waits up to 60 seconds.
- **WhatsApp** runs on Meta's test number; the two message templates are submitted once the number is registered.
- **n8n runs locally.** On the live site, "tell the team" journey steps are skipped; intake from n8n is shown in the video.
- **Telegram** bot alerts are wired but not switched on yet.
- **AI is a draft, never the sender.** Every suggested reply waits for a person; the evaluation score is on ten invented
  messages, not real customer data.

## Built by

Narasimha Murthy SN, .NET and automation developer. Portfolio: https://narasimhasn.com ·
Book an intro call: https://cal.com/narasimha-murthy-sn/intro-call · Other builds:
[ClaimsDesk](https://github.com/narasimhasn06/claimsdesk) (AI claims document automation) and
[ServiceDesk](https://github.com/narasimhasn06/servicedesk) (lead-to-payment automation).
