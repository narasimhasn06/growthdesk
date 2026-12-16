# Voice booking agent (Day 13)

Harbourline Estates' AI receptionist, **Chloe**, runs on ElevenLabs Agents. She answers a call, says it is recorded,
looks the caller up, offers free valuation times from GrowthDesk's booking diary, and books or cancels them. Every
booking she makes shows up in four places:

- the **Bookings** page (the diary, a week at a time),
- the contact: a **Bookings** card, and a call in the **Calls** card marked *Answered by voice agent*,
- the **inbox** thread: the confirmation text (or cancellation text), through the usual send check,
- a **📅 team alert** on Telegram (and Slack, if set).

The team can add and cancel bookings on the Bookings page too; those go through the same code path.

## How it fits together

```
caller ──► ElevenLabs agent (Chloe) ──server tools──► gateway /api/hooks/voice/* ──► CRM BookingService
                                     X-Voice-Key header                              │
                                     agent_id, conversation_id                       ├─ bookings table (one diary)
                                                                                     ├─ calls (answered by voice agent)
                                                                                     ├─ outbox → SMS confirmation
                                                                                     └─ team alert (Messaging)
```

- **Auth.** The tools send `X-Voice-Key`. The value lives in an ElevenLabs workspace secret (`growthdesk_voice_key`)
  and in GrowthDesk as `Voice:ToolKey` (`VOICE_TOOL_KEY` in `.env`, `Voice__ToolKey` on Render). No key set on the
  server = every tool call is refused (401).
- **Which workspace.** Each tool sends `agent_id` from the agent's `system__agent_id` variable. The workspace whose
  *ElevenLabs agent ID* matches (Workspace page → Voice booking agent) and has the agent switched on answers.
- **Always 200.** Every tool answers `{ ok, say, … }`. `say` is a plain sentence for the agent to pass on, so a full
  diary, an unclear day or a taken slot never breaks the call.
- **The diary.** One calendar per workspace. A slot is free when no *Booked* row overlaps it; a partial unique index
  stops two callers taking the same start at the same moment. Times are offered on the booking days, from the start
  hour, one booking length apart, at least the notice hours ahead and up to 21 days out, in the workspace's time zone.
- **The text.** A voice booking counts as the caller getting in touch, so the confirmation text may go without an SMS
  consent record (the 24-hour reply window, as for a missed call), but only in texting hours. A booking the team adds
  needs SMS consent on record, or the text is blocked (the booking still stands).

## The tools

All are `POST https://growthdesk-ubvh.onrender.com/api/hooks/voice/<tool>` with JSON bodies.

| ElevenLabs tool | Path | Body (LLM fills the rest) | Returns |
|---|---|---|---|
| `find_caller` | `/caller` | `agent_id`*, `phone` | `known_caller`, `first_name`, `bookings[]` (`booking_id`, `title`, `when`) |
| `check_free_times` | `/slots` | `agent_id`*, `day`, `part_of_day` | `slots[]` (`slot_id`, `when`); a full day returns the nearest free times instead |
| `book_valuation` | `/book` | `agent_id`*, `conversation_id`*, `slot_id`, `first_name`, `last_name`, `phone`, `email`, `notes` | `booking_id` |
| `cancel_booking` | `/cancel` | `agent_id`*, `conversation_id`*, `phone`, `booking_id` | `booking_id` |

\* filled from system variables (`system__agent_id`, `system__conversation_id`), not by the LLM.

`day` is the caller's words: *tomorrow*, *Friday*, *next Wednesday*, *the 20th*, *17 December*, *2026-12-17*, or empty
for the soonest. `slot_id` is the UTC start (`2026-12-17T10:00Z`) exactly as `check_free_times` returned it.

## Recording notice

Chloe's first message says the call is recorded and transcribed. If the caller objects, she offers to have the team
text them instead and ends the call politely; nothing is booked without them hearing the notice.

## Setting it up

1. **Key.** Make a random key in PowerShell and copy it (don't paste it in chat or a screenshot):
   ```powershell
   -join ((1..32) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) }) | Set-Clipboard
   ```
   Put the same value in three places: `.env` → `VOICE_TOOL_KEY=`; Render → `Voice__ToolKey`; ElevenLabs →
   Agents → *Secrets* (workspace secrets) → new secret named `growthdesk_voice_key`.
2. **Agent ID.** `ELEVENLABS_HARBOURLINE_AGENT_ID` in `.env` and `ElevenLabs__HarbourlineAgentId` on Render. The Day 13
   start-up step ties Harbourline to it and switches the agent on (once). Or paste it on the Workspace page.
3. **Tools.** The four webhook tools above, each with header `X-Voice-Key` → secret `growthdesk_voice_key`, response
   timeout 20 s (Render's free service can take a moment to wake), attached to the agent.
4. **Try it.** ElevenLabs → the agent → *Test AI agent* (in the browser, no phone line), or its shareable talk page.
   Say a UK mobile like 07700 900 6xx so the text lands on a fake number.

## Going live on a phone number (later)

Import the Twilio number into ElevenLabs (Agents → Phone numbers) and assign Chloe. Then `system__caller_id` is the
caller's number, and the prompt can look them up before asking. Keep Day 12's missed-call text-back on a different
number, or route the Twilio number to ElevenLabs only in office hours.

## Limits (on purpose, for the demo)

- One diary per workspace (one valuer). Several staff calendars, buffers between bookings and Google Calendar sync are
  Phase 3 work.
- A caller can hold one upcoming booking; to move it, the agent cancels, then books the new time.
- Every call is filed from Day 14, booked or not (below).

## Call summaries and the call list (Day 14)

```
call ends ──► ElevenLabs post-call webhook ──► POST /api/hooks/voice/post-call (HMAC checked)
                                                   │ files the call (or adds to the one a booking filed), matches the caller
                                                   ▼
                                          CallAiWorker → CallAnalyzer (AI, or rules when AI is off)
                                                   │ summary · up to 4 action items · interest · timeframe
                                                   ▼
                                  caller waiting for us? → follow-up draft in the AI queue (email if allowed, else SMS)
                                                   ▼
                     8am (workspace time) → CallListWorker → today's call list: email + Telegram top 5 · Calls page · dashboard
```

- **Webhook.** ElevenLabs → Workspace settings → *Post-Call Webhook* → *Create webhook*, URL
  `https://growthdesk-ubvh.onrender.com/api/hooks/voice/post-call`, transcription events. ElevenLabs shows a secret once:
  put it in `.env` (`VOICE_WEBHOOK_SECRET`) and on Render (`Voice__WebhookSecret`). The header `ElevenLabs-Signature`
  (`t=…,v0=…`, HMAC-SHA256 of `{t}.{raw body}`) must match and be under 30 minutes old; a retry is a Duplicate.
- **Who called.** The phone line's own number (a real call), else the number given to the booking tools, else the
  agent's `caller_phone` data field. A caller who gave no number is filed with no contact, visible to managers only.
- **Analysis.** The transcript leaves GrowthDesk with names, emails, links and phone numbers masked, under the shared
  AI hourly cap. Without AI, ElevenLabs' own summary and simple rules are used.
- **Follow-up.** Only when the caller is waiting for us (a callback, a cancelled booking): a draft in the AI queue, never
  sent by itself. Email when the contact has an address the send check allows (email consent), else SMS (the call's
  24-hour reply window). A booked valuation already got its confirmation text, so it gets no draft.
- **Call list.** Points per reason (call back owed 40, missed call 35, texter handover 35, hot lead 30, qualified lead or
  valuation in the next 36 hours 20, warm lead 15), plus timeframe (soon 20, within a few months 10), messages this week
  (5 each, up to 20) and 10 for anything in the last day; capped at 100. Someone leaves the list when a team member
  replies, approves the follow-up, answers their call, or presses *Mark done*.
- **Morning send.** The email goes to the workspace's alert recipients (Settings → alert emails), Telegram to the team
  chat. The free Render service sleeps, so "8am" is the first check after 8am; it sends once a day. *Send now* on the
  Calls page sends at once.
