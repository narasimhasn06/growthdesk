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
- Calls where nothing is booked or cancelled aren't filed yet; Day 14 adds the post-call webhook (summaries and the
  call list for every call).
