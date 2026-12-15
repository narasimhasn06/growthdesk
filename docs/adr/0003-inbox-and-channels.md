# ADR 0003: Conversations live in the CRM service; the Messaging service owns the channels

Status: accepted (Day 6)

## Context
Day 6 adds a unified inbox: email, SMS, WhatsApp, Telegram and a website chat widget, with every message from a person
landing in one thread per contact. ADR 0001 named a later Inbox service. ADR 0002 already put consent, texting hours and
the send outbox in the CRM service, next to the contact. Provider keys (Brevo, Twilio, Meta, Telegram) were bound in the
Messaging service on Day 2.

## Decisions
1. **Conversations and messages are CRM tables** (`inbox_channels`, `conversations`, `inbox_messages`, `chat_sessions`).
   A thread belongs to a contact, an opt-out keyword changes the contact's consent, and a reply must pass the Day 5 send
   check: all of that is CRM data, so keeping it together avoids a chatty service boundary. The Inbox service in ADR 0001
   is dropped for now; it can still split out when the AI work (Day 8) needs it.
2. **The Messaging service is the only place that talks to providers.** It checks every webhook's signature, turns each
   provider's payload into one shape (`Inbound`) and hands it to the CRM; it reads the IMAP mailbox; and it sends what
   the CRM's outbox asks it to. Provider secrets never reach the CRM.
3. **Service-to-service calls use `/internal/...` endpoints with a shared key** (`X-Internal-Key`, `INTERNAL_API_KEY`).
   The gateway has no route to `/internal`, and the services publish no ports, so these endpoints are reachable only
   inside the Docker network (Render's private network in production).
4. **A webhook finds its workspace by the business address it came in on** (`inbox_channels`: the mailbox, the Twilio
   number, the WhatsApp phone number id, the Telegram bot, the widget key). One address belongs to one workspace.
5. **Live sending is off by default.** The demo contacts have invented numbers and addresses, so SMS and WhatsApp go out
   only to `CHANNELS_TEST_RECIPIENTS` and other email goes to the local SMTP server (Mailpit); the rest are dry runs that
   say why. `CHANNELS_LIVE_SEND=true` turns it on for a real deployment.
6. **Replies to someone who wrote in** need no consent record for 24 hours (they started the conversation) and skip
   texting hours for 30 minutes (they are in the conversation now). An opt-out always wins.

## Consequences
- The CRM's outbox stays the single path for anything that reaches a person, so consent, texting hours and the
  opt-out rule apply to inbox replies, journeys (Day 9) and AI replies (Day 8) alike.
- If the Messaging service is down, inbound webhooks get 502 and the providers retry; outbound messages wait and are
  tried again five times, two minutes apart.
- One Twilio number and one WhatsApp number per deployment for sending; each workspace's own number arrives with Day 10.

## Alternatives considered
| Option | Why not now |
| --- | --- |
| A separate Inbox service with its own tables | Every inbound message would need CRM calls for the contact and consent; two services, one job |
| Provider keys in the CRM service | Spreads secrets and provider code across services; Messaging already has them |
| n8n relaying every webhook | Fine for glue (Day 5's opt-out hook stays), but signatures, retries and tests belong in code |
| Twilio for WhatsApp too | Meta's Cloud API directly is cheaper and is what the Upwork posts ask for (ADR 0001, decision 6) |
