# ADR 0001: GrowthDesk architecture

Status: accepted (Day 1)

## Context
GrowthDesk is one AI growth hub for small businesses: lead capture, a unified inbox, AI replies that wait
for approval, a voice booking agent, commerce events and an AI agent team. Three fictional businesses
(Harbourline Estates, Northpaw Treats, Falcon Sports Academy) share one platform. It is built by one
developer on free tiers, reusing what already works in ClaimsDesk.

## Decisions
1. Same stack as ClaimsDesk: React + Vite + Tailwind web app, ASP.NET Core (.NET 10) services, Postgres,
   n8n for workflows, Docker, GitHub Actions. Hosting: Vercel (web), Render (API), Neon (Postgres).
2. One gateway (YARP) in front of every service. Sign-in, MFA, roles, rate limits and routing live there
   once; webhooks, the voice agent and the MCP server come in through it too.
3. One service per area (CRM, Messaging; later Inbox, AI, Commerce, Agents), each with its own schema in
   one Postgres database and its own migrations. Services call each other over HTTP, never another
   service's tables. The alert worker is the one reader across schemas, of error_log only.
4. Multi-tenancy from Day 3: one database, a WorkspaceId on every workspace-owned row, enforced by an EF Core
   query filter and checked against the signed-in user's workspace memberships.
5. Shared code is copied from ClaimsDesk into GrowthDesk.Shared, not published as a package.
   The copy is recorded in scripts/copy-from-claimsdesk.ps1.
6. WhatsApp through the Meta Cloud API directly (ClaimsDesk already shows the Twilio route); SMS and the
   voice number through Twilio; payments through Razorpay test mode.
7. AI calls go through Microsoft.Extensions.AI with Gemini as the default and Claude switchable by config;
   every AI reply to a customer waits in an approval queue until a person approves it.
8. A Python service (FastAPI + LangGraph + pgvector) joins in Phase 4, behind the same gateway.

## Consequences
- Auth, auditing, error alerts and report-a-problem work from Day 1 because they are proven code.
- Fixes to shared code are made in both repos by hand.
- Row-level tenancy keeps one schema per service, but every query must respect the workspace filter;
  tests check that one workspace never sees another's data.

## Alternatives considered
| Option | Why not now |
| --- | --- |
| Schema or database per tenant | Three demo tenants don't justify per-tenant migrations |
| One big service | Loses the service-per-area story the jobs ask about; harder to add Python later |
| Shared NuGet package | Packaging and versioning cost more than they save for two repos |
| GoHighLevel as the core | Locks the demo to one vendor; kept as an optional Phase 5 comparison |
