# ADR 0013: Claude works through an MCP server, as the user, and sends nothing

Date: 27 Dec 2026 (Day 30). Status: accepted.

## Context

Several of the jobs behind this project ask for a CRM that Claude can use. An outside AI then reads customers' data and changes
records, while customers can write text that it will read.

## Decision

1. **OAuth, no pasted keys.** Custom connectors in the Claude apps sign in with OAuth; fixed keys are a beta for some
   organizations. The gateway already knows the users and their second step, so it issues the tokens.
2. **Claude's token is not our token.** Claude gets a random string that opens `/api/mcp` only. The gateway swaps it on every call
   for a two-minute token of the user. So Disconnect and a locked account work at once, and the services check one kind of token.
3. **The CRM holds the limits, closed by default.** A call from Claude may read what the user may read, and change something only
   through an endpoint marked `[ConnectorMayWrite]`: a note, a stage, a draft. The MCP server's own list is a second lock.
4. **Drafts, not messages.** They wait in the approval queue of ADR 0004.
5. **The checker (ADR 0010) advises on these drafts** instead of holding them back. A person told Claude what to write, such as a
   time to offer, and that is often right without being in the conversation.
6. **The MCP server lives in the Python service**, with the official SDK and no sessions, so a restart loses nothing.
7. **Only Claude may connect, and its document is not fetched.** Claude names itself by an address on claude.ai. The standard way is
   to fetch the document there. We compare with the two documented callbacks instead: no open registration, and no request to an
   address that a stranger chose.

## Consequences

- Other MCP clients can't connect until `ConnectRules` knows them. If Anthropic changes its callback, the rule must change too.
- Names and messages reach Claude. The consent page says it; a business has to be allowed to do that with its customers' data.
- Moving a lead can start a journey that messages the customer. The tool asks for a yes first, which rests on Claude passing it on.
- Each call costs a few small database queries in the gateway.
- Drafts from Claude don't count in the inbox AI's scores (ADR 0012).

## Alternatives considered

| Option | Why not |
| --- | --- |
| A personal key in a header | Doesn't work in the Claude apps for most accounts, and people paste keys into chats |
| Dynamic client registration | Anyone could write rows into the database; Claude doesn't need it |
| A hosted sign-in service | Another account and cost, and the users would have to live there |
| Our normal access token for Claude | Would open the whole API, and couldn't be taken back before it runs out |
| Letting Claude send, with a setting | One trick in a customer's message could then reach another customer |
