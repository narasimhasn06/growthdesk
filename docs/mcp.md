# GrowthDesk in Claude (Day 30)

An MCP server lets Claude work in GrowthDesk as the person who connected it: search contacts, read conversations, add notes, move
leads and write drafts. Why it is built this way: [ADR 0013](adr/0013-claude-through-mcp.md).

## Connect it

1. Open the **Agents** page. That wakes the live site: after a quiet spell it needs about a minute, and Claude waits 10 seconds.
2. In Claude: Customize, Connectors, add a custom connector with the address from the card "Use GrowthDesk from Claude"
   (live: `https://growthdesk.narasimhasn.com/api/mcp`).
3. Sign in to GrowthDesk, choose a workspace and what Claude may do, and press Allow.

In Claude Code: `claude mcp add --transport http growthdesk <address>`, then `/mcp` to sign in. That also works with the local
address, `http://localhost:5174/api/mcp`, while `npm run dev` runs. The Claude apps can't reach a local address.

A connection is for one workspace and lasts 90 days. **Disconnect** on the Agents page ends it at once.

## The tools

| Tool | Changes something? | What it does |
| --- | --- | --- |
| `get_workspace` | no | The business, your role, the house style for messages, the pipelines and stages; which stages start a journey |
| `search_contacts` | no | By a part of a name, email, phone or company; by Hot, Warm or Cool |
| `get_contact` | no | Details, leads with stage and score, the last 20 notes |
| `get_conversation` | no | The latest messages, which channels may be used now, the waiting draft |
| `add_note` | yes | A note for the team, signed "Ava Admin (Claude)" |
| `move_lead` | yes | To another stage of the same pipeline, by name |
| `draft_message` | yes | A message in the approval queue. It is not sent |

The skill in [`skills/growthdesk-crm`](../skills/growthdesk-crm/SKILL.md) teaches Claude the order of work.

## One call, step by step

```
Claude ─▶ /api/mcp, with Claude's own token
           gateway: token known, not expired, connection not ended, user not locked?   no → 401: Claude asks you to sign in
             └─ swaps it for a token of that user, good for 2 minutes, with the workspace and "read" or "write" in it
                 └─▶ agents service: the tool (app/connector.py)
                       └─▶ CRM: member? this workspace? may this connection write? is this one of the three writes?
```

## What it can't do

| Limit | Held by |
| --- | --- |
| Send, approve or reject a message; change a contact, a setting, a member; delete anything | The CRM: a call from Claude may only use endpoints marked `[ConnectorMayWrite]` |
| Leave its workspace, or see more than the person sees | The CRM |
| Change anything on a "Read only" connection | The CRM |
| Use another part of the API with its token | The gateway: the token opens `/api/mcp` only |

**One way a customer can still get a message:** moving a lead can start a journey, and journeys send by themselves. `move_lead`
refuses such a stage until `start_journey` is true, and Claude is told to ask you first. That "yes" is Claude's word, not a check
GrowthDesk can make. In Claude, let `move_lead` ask for your approval each time.

**Customers' words.** Messages and notes that Claude reads may hold text that tries to give it orders. The server tells Claude to
treat them as data, but that is advice to a model. The table above is what holds if it fails.

**Personal data.** Unlike the agents in GrowthDesk, which never get names, Claude receives what it reads: names, contact details,
messages. The consent page says so.

## Sign-in, for the technical reader

| Address | What |
| --- | --- |
| `/.well-known/oauth-protected-resource/api/mcp` | Which server signs people in |
| `/.well-known/oauth-authorization-server` | Its addresses and what it supports |
| `/connect` | The consent page (web app) |
| `POST /api/oauth/request`, `/answer` | What the page shows; the person's yes or no |
| `POST /api/oauth/token` | A code or a refresh token for new tokens |
| `GET /api/oauth/connections`, `DELETE …/{id}` | The signed-in user's connections |

OAuth 2.1 with PKCE. Codes last 5 minutes, access tokens 1 hour, refresh tokens 30 days; codes and refresh tokens work once. A code
or an old refresh token that comes back ends the connection. A refresh may be repeated within 60 seconds, for an answer that got lost.
Only hashes are stored (`identity.mcp_connections`, `identity.mcp_tokens`). Each user has at most 20 connections; a new one takes
the place of the one unused for longest.

`Mcp__PublicUrl` sets the site's address; without it `Journeys__AppBaseUrl` is used, so the live site needs no new setting.

## Limits

- Only Claude can connect: client addresses on claude.ai or claude.com, answers to Claude's callback or a local `/callback`.
- Notes can't be edited. A manager can delete one.
- The checker reads a draft from Claude but only leaves a remark.
- The gateway's limit of 120 requests a minute counts per address, and Claude's apps share a few.

## The files

`gateway/…/Connect/` · `services/agents/app/connector.py` · `services/crm/…/Endpoints/NoteEndpoints.cs`,
`Data/WorkspaceFilter.cs` · `shared/…/Auth/ConnectorClaims.cs` · `web/src/pages/ConnectPage.tsx`,
`components/ClaudeCard.tsx`, `NotesCard.tsx` · tests: `ConnectTests.cs`, `ConnectorTests.cs`, `test_connector.py`
