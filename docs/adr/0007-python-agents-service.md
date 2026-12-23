# ADR 0007: The AI agents run in a Python service behind the gateway

Date: 23 Dec 2026 (Day 24). Status: accepted.

## Context

Phase 4 adds an AI agent team, document search and an MCP server. The jobs behind it (#9 above all) ask for Python:
FastAPI, LangGraph and a vector search. ADR 0001 (decision 8) planned one Python service behind the same gateway. The
live API is one Render free instance (512 MB) that already holds three .NET processes.

## Decision

1. `services/agents` is a FastAPI service in its own container. Users reach it only at `/api/agents/*` on the gateway,
   which applies the same sign-in and rate limits as for the .NET services.
2. On the live site it is a second Render free web service, so it has a public address. It therefore refuses every call
   (except `/health`) that lacks `X-Internal-Key`. The gateway adds that key and sends on only the headers the service
   needs: no cookies, no visitor address, no key a caller made up.
3. It checks the user's access token again itself: signature, issuer, audience, expiry and role. The gateway key says
   "this came through the gateway"; the token says who is asking. Both are needed.
4. It reads and changes GrowthDesk data only through the CRM's API, **as the signed-in user**. Membership, seat and
   viewer rules stay in one place. It never gets the CRM's tables or uses the internal key towards the CRM.
5. It has no tables on Day 24. From Day 25 its own live in an `agents` schema in the same Postgres (ADR 0001, decision 3).
6. AI calls use the same provider setting, default models and price list as the CRM, with their own hourly cap.

## Consequences

- An agent can never see more than the person who started it. Work with no signed-in user (schedules, Day 28 on) will
  need its own identity, decided then.
- A second service can be asleep when the first is awake: the first agents page after a quiet spell can take about a
  minute. Both services share Render's 750 free hours a month, so only one of them can be kept awake all month.
- The token's signing key is now held by two hosts. If agents ever belong to someone else, move to a key pair, so
  this service can check tokens without being able to make them.
- On the live site its calls to the CRM go through the public gateway and share one rate-limit bucket (120 a minute).

## Alternatives considered

| Option | Why not |
| --- | --- |
| A fourth process in the Render container | Python with LangGraph next to three .NET processes risks the 512 MB limit; one crash restarts everything |
| Agents in .NET | Works, but does not show the Python, LangGraph and FastAPI work the jobs ask for |
| Call the CRM with the internal key | Every permission rule would have to be written again in Python, and a mistake would leak across workspaces |
| Trust the gateway and skip the token check | One wrong setting would open every workspace |
