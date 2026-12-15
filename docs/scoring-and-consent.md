# Lead scoring, consent and texting hours (Day 5)

All of it lives in the CRM service (see [ADR 0002](adr/0002-consent-in-crm.md)).

## Scoring

Each workspace has up to 30 rules. Every active rule that matches a lead adds its points (negative points
subtract); the total is kept between 0 and 100.

| Rule | Matches when | Value |
| --- | --- | --- |
| SourceContains | the lead's or the contact's source contains one of the words | `zillow\|referral` |
| HasTag | the contact has the tag | `seller` |
| NotesContain | the lead's notes or title contain one of the words | `asap\|this month` |
| ValueAtLeast | the lead's value is at least the amount | `400000` |
| HasEmail / HasPhone | the contact has one | (none) |
| CreatedWithinDays | the lead is at most this many days old | `2` |

Bands: **Hot** from `HotAt` (60), **Warm** from `WarmAt` (30), else **Cool**. A contact's band is its hottest open lead.

When a lead is scored:

- intake (webhook, sample, CSV import), a new lead, an edit to the lead's title or value, an edit to the contact;
- every open lead, when a manager saves the rules or presses **Rescore all**;
- one lead, when someone presses **Rescore** on the lead page;
- every hour, open leads not scored for 12 hours, so "new in the last N days" wears off by itself.

### The one-line reason

The reason is always written from the rules first: `Hot (65): Wants to sell +20, Valuation quiz or request +20, …`.
When `Ai:Provider` is `Gemini` or `Claude` and the key is set, a background worker replaces it with one AI
sentence when a lead's band changes (and on the Rescore button). Limits:

- the AI never sets the score, only explains it;
- it sees the business type, the band, the matched rules, the lead title and the enquiry text with emails and
  long numbers masked, and the enquiry is marked as data;
- one sentence of at most 25 words; output with an `@`, a long number or a link is thrown away;
- at most `Ai:MaxCallsPerHour` calls (60) across all workspaces, 10 s timeout, never inside a request;
- any problem keeps the rules line, and the log says why (a warning, not an error alert).

## Consent

Consent is kept per contact and per channel (Email, SMS, WhatsApp, Telegram, Call) as an append-only history.
Each row has the status (Granted or Withdrawn), where it came from, what proves it, when and who recorded it.
The latest row per channel is that channel's status; no row means no consent.

- **Opt-out on any channel stops all channels**: it writes a Withdrawn row for every channel and blocks every
  message still waiting for that person.
- A seat can record consent and opt-outs for its own contacts. After an opt-out, only a manager can record
  consent again, and only with evidence.
- Intake records consent from the form: a general box (`consent`, `marketing_consent`, `opt_in`) covers email,
  SMS and WhatsApp for the addresses given; channel boxes are `email_consent`, `sms_consent`, `whatsapp_consent`
  and `call_consent`; `consent_text` keeps the wording the person agreed to.
- Opt-out keywords, as the whole message: STOP, STOPALL, UNSUBSCRIBE, CANCEL, END, QUIT, OPTOUT, REVOKE and a few
  more, plus Arabic إيقاف / توقف / إلغاء. `POST /api/hooks/{workspace}/opt-out` with an n8n/API source key and
  `{ "phone" or "email", "text", "channel" }` applies them.

## Texting hours

SMS, WhatsApp, Telegram and calls go out only between `TextingStartHour` and `TextingEndHour` (8:00–20:00 by
default, set per workspace) in the contact's own time zone. Email has no quiet hours.

The contact's zone is the one set on the contact, else a guess from the phone's country code (+971 Dubai,
+44 London, …), else the workspace's. Falcon's families keep UK mobiles but live in Dubai, so the demo sets
their zone on the contact.

## The outbox

`POST /contacts/{id}/messages` checks consent and texting hours and saves the message as:

| Status | Meaning |
| --- | --- |
| Queued | allowed now; the worker sends it within 30 s |
| Deferred | outside texting hours; waits until the next start time |
| Blocked | no address, no consent or opted out (kept, with the reason) |
| Sent | handed to the channel (a dry run until Day 6) |
| Failed | the channel refused it |

The worker checks consent and hours again just before sending, so a STOP that arrives while a message waits
still stops it. Day 6 swaps the dry-run sender for Brevo, Twilio and the Meta Cloud API.
