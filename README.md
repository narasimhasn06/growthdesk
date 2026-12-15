# GrowthDesk

One AI growth hub for small businesses: lead capture, a unified inbox across email, SMS, WhatsApp,
Telegram and web chat, AI replies that wait for approval, and a voice agent that books appointments.
Three fictional businesses share the platform: Harbourline Estates (property), Northpaw Treats
(Shopify pet treats) and Falcon Sports Academy (Arabic/English WhatsApp).

> Status: Phase 1, CRM core. Built in public, day by day. All data is fake.

## Run it locally

Needs Docker Desktop, .NET 10 SDK and Node 22.

1. Copy `.env.example` to `.env` and set the four required values. For AI labels, summaries and suggested replies, also set
   `AI_PROVIDER` and its key (a free Gemini key works); without one, keyword rules label messages.
2. `docker compose up -d --build` (API at http://localhost:8090, email inbox at http://localhost:8026,
   n8n at http://localhost:5680, a test mailbox on localhost:3025, the chat widget demo at http://localhost:5174/chat-demo.html)
3. `cd web`, `npm ci`, `npm run dev`, then open http://localhost:5174
4. Sign in as admin@growthdesk.test, agent@growthdesk.test or viewer@growthdesk.test with your
   `SEED_DEFAULT_PASSWORD`. Admin and Agent set up an authenticator app on first sign-in.

## Layout

| Folder | What it is |
| --- | --- |
| gateway/ | Sign-in, MFA, roles, rate limits, routing to the services |
| services/crm/ | Workspaces, contacts, leads, pipelines (Day 3); lead intake, de-duplication, routing, CSV import (Day 4, [docs/intake.md](docs/intake.md)); lead scoring, consent, texting hours and the send outbox (Day 5, [docs/scoring-and-consent.md](docs/scoring-and-consent.md)); the unified inbox, one conversation per contact (Day 6, [docs/inbox.md](docs/inbox.md)); AI labels, summaries and suggested replies that wait for approval, with an evaluation set (Day 8, [docs/ai.md](docs/ai.md)) |
| services/messaging/ | Alert emails (Day 8: the AI approval queue backing up), problem reports; the channels from Day 6: webhooks (Twilio, WhatsApp, Telegram), IMAP email, sending by Brevo, Twilio, WhatsApp and Telegram |
| shared/ | Audit log, auth, errors, logging, field encryption |
| web/ | React + Vite + Tailwind app |
| n8n/workflows/ | n8n lead-intake and error-handler workflows to import |
| docs/adr/ | Architecture decisions |

## Tests

Create a `growthdesk_test` database, set `TEST_DB` to its connection string, then run `dotnet test GrowthDesk.slnx`.
CI runs the .NET tests, the web lint and build, a Docker smoke test through the gateway, and a secret scan.

## Architecture

See [ADR 0001](docs/adr/0001-architecture.md), [ADR 0002](docs/adr/0002-consent-in-crm.md) (why consent lives in the CRM service)
[ADR 0003](docs/adr/0003-inbox-and-channels.md) (conversations in the CRM, channels in the Messaging service)
and [ADR 0004](docs/adr/0004-ai-replies-need-approval.md) (AI on messages, every reply approved by a person).
