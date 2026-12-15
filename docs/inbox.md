# Unified inbox (Day 6)

Every message a person sends to a workspace — email, SMS, WhatsApp, Telegram or the website chat — lands in **one
conversation per contact**. Replies go out through the Day 5 send check, so consent, opt-outs and texting hours apply.
Why it is split the way it is: [ADR 0003](adr/0003-inbox-and-channels.md).

## How a message travels

| Step | Inbound | Outbound (a reply) |
| --- | --- | --- |
| 1 | Provider calls `/api/channels/hooks/...` through the gateway (IMAP is read every 20–60 s) | Team member posts `/inbox/conversations/{id}/reply` |
| 2 | Messaging checks the signature and turns it into one shape | CRM checks consent, the reply window and texting hours |
| 3 | Messaging posts it to the CRM's `/internal/inbox/inbound` | Allowed: queued; outside hours: deferred; else blocked (kept, with the reason) |
| 4 | CRM finds the workspace by the business address, then the contact by email / phone / Telegram chat (or creates one) | The outbox worker checks again and calls Messaging's `/internal/channels/send` |
| 5 | An opt-out keyword (STOP, UNSUBSCRIBE, إيقاف…) withdraws every channel | Messaging sends it, or makes it a dry run that says why |
| 6 | The message joins the conversation; a provider retry with the same id is ignored | Delivery receipts (Twilio, WhatsApp) move it to Delivered and Read |

## Channels

| Channel | Provider | Business address (inbox_channels) | Receiving needs | Sending needs |
| --- | --- | --- | --- | --- |
| Email | IMAP in, Brevo or SMTP out | the mailbox address | `IMAP_*` (GreenMail locally) | Brevo key for live recipients; SMTP (Mailpit) for the rest |
| SMS | Twilio | the Twilio number (E.164) | `TWILIO_AUTH_TOKEN`, `PUBLIC_WEBHOOK_BASE_URL` | the account keys and `TWILIO_FROM_NUMBER` (Day 10) |
| WhatsApp | Meta Cloud API | the phone number id | `WHATSAPP_APP_SECRET`, `WHATSAPP_VERIFY_TOKEN` | `WHATSAPP_ACCESS_TOKEN`, `WHATSAPP_PHONE_NUMBER_ID` |
| Telegram | Bot API | `bot` | `TELEGRAM_WEBHOOK_SECRET` + setWebhook | `TELEGRAM_BOT_TOKEN` |
| Web chat | the widget (`web/public/chat-widget.js`) | the widget key `wk_…` | nothing | nothing: replies show in the open widget |

Demo set-up (the Day 6 start-up step): Harbourline has the GreenMail mailbox `harbourline@growthdesk.local`, the Twilio
number and a widget; Northpaw a mailbox and a widget; Falcon a mailbox, the WhatsApp test number, the Telegram bot and a
widget. Managers change them with `PUT /api/crm/w/{ws}/inbox/channels/{channel}`.

## Rules

- **Live sending is off** (`CHANNELS_LIVE_SEND=false`): SMS and WhatsApp reach only `CHANNELS_TEST_RECIPIENTS`; email to
  anyone else goes to SMTP (Mailpit locally); everything else is a dry run, and its outcome says why.
- **Reply window:** if they wrote on that channel in the last 24 hours, a reply needs no consent record; in the last
  30 minutes, texting hours don't hold it back. A Withdrawn record (an opt-out) always blocks.
- **WhatsApp's own 24-hour rule:** after 24 hours of silence Meta accepts only approved templates (Day 9); the reply
  fails with that explanation.
- **Web chat:** the widget key is public; it opens a session whose token reads only that visitor's chat since it began.
  A visitor gets a contact on their first message, not on a page view. 20 messages per 5 minutes per visitor.
- **Seats** see conversations of their own contacts and those assigned to them; **viewers** read only; only
  **managers** assign, change channels or simulate messages.

## API (all under `/api/crm/w/{ws}`, signed in)

| Method | Path | What |
| --- | --- | --- |
| GET | `/inbox/conversations?status=open\|closed\|all&channel=&unread=true&search=&stageId=&urgency=` | List, newest first, with unread counts, top lead and urgency (stageId and urgency from Day 7) |
| GET | `/inbox/conversations/{id}` | Thread (last 100 messages), contact, and what each channel would do with a reply now |
| POST | `/inbox/conversations/{id}/reply` | `{ channel?, body, subject? }`; channel defaults to where they last wrote |
| POST | `/inbox/conversations/{id}/read` | Unread to 0 |
| PUT | `/inbox/conversations/{id}/status` | `{ status: Open \| Closed }` |
| PUT | `/inbox/conversations/{id}/assignee` | `{ memberId }` (manager) |
| GET/POST | `/contacts/{id}/conversation` | Find / open a contact's thread |
| GET / PUT | `/inbox/channels`, `/inbox/channels/{channel}` | The workspace's addresses (`"new"` makes a new widget key) |
| POST | `/inbox/simulate` | `{ channel, from, name?, subject?, text }`: files a message exactly as a webhook would (manager) |

Public: `/api/channels/hooks/{twilio/sms, twilio/status, whatsapp, telegram}` (signed by the provider) and
`/api/hooks/{ws}/chat/{sessions, messages}` (widget). `GET /api/channels/status` shows which providers are ready.

## Connecting the real providers (optional, needs a public URL)

Run a tunnel to the gateway (`cloudflared tunnel --url http://localhost:8090`), put its https address in
`PUBLIC_WEBHOOK_BASE_URL`, then:

- **WhatsApp:** Meta app → WhatsApp → Configuration → Callback URL `<base>/api/channels/hooks/whatsapp`, Verify token =
  `WHATSAPP_VERIFY_TOKEN`, subscribe to `messages`. Add your own phone as a test recipient in Meta and in
  `CHANNELS_TEST_RECIPIENTS`.
- **Telegram:** `https://api.telegram.org/bot<token>/setWebhook?url=<base>/api/channels/hooks/telegram&secret_token=<TELEGRAM_WEBHOOK_SECRET>`.
- **Twilio (Day 10, once a number is bought):** the number's "A message comes in" webhook → `<base>/api/channels/hooks/twilio/sms`.
- **Real mailbox:** `IMAP_HOST`, `IMAP_PORT=993`, `IMAP_SECURITY=SslOnConnect`, `IMAP_USER`, `IMAP_PASSWORD` (an app
  password), and set Harbourline's Email channel address to that mailbox.

## Inbox screen (Day 7)

`/inbox` in the web app (`web/src/pages/InboxPage.tsx`, `web/src/components/inbox/`). Three parts:

- **Thread list** with filters kept in the address bar, so a link or Back restores them: workspace (one, or "All my
  workspaces", which asks each workspace and merges the lists), channel, stage (one workspace only), urgency, status
  (open, closed, all), unread, and a search that waits for a pause in typing. Sort by newest or most urgent (most
  urgent first; inside a level, whoever has waited longest first). Lists refresh every 10 seconds, an open thread every 5.
- **Conversation** with the messages, each outbound one showing its status (Queued, Deferred, Sent, Delivered, Read,
  Blocked, Failed) and why. Opening it marks it read. Managers assign it; managers and seats close or reopen it.
- **Reply box** listing each channel with what the Day 5 send check would do right now (Allowed, Deferred, Blocked and
  the reason). It starts on the channel they last wrote on unless that one is blocked. Email has an optional subject.
  Ctrl+Enter sends. Viewers read only.
- **Contact panel** (beside the thread on wide screens, behind "Details" on smaller ones): contact details, urgency and
  why, the top lead's stage (movable), score and reason, and consent per channel with their local time.

**Urgency (rule-based, `Inbox/InboxUrgency.cs`).** High: they wrote last and are waiting, and they are a hot lead or
have waited an hour or more. Normal: they wrote last and are waiting. Low: the team answered last, the thread is
closed, or they opted out. The list API filters by it with `?urgency=High|Normal|Low` and returns `urgency` and
`urgencyReason` on each row. Day 8 adds an AI urgency per message beside it.

Other list parameters added on Day 7: `stageId` (conversations whose contact has a lead in that stage). Each row now
also carries the contact's top lead (`leadId`, `stageId`, `stageName`, `stageKind`): the hottest open lead, else the latest.

Layout: one column on phones (list, then the thread with a Back button and the reply box above the bottom bar), list
plus thread from 768 px, and the contact panel as a third column from 1280 px. Colours come from the theme tokens, so
light, dark and system all work without extra code.
