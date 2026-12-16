# Missed-call text-back (Day 12)

When someone calls a workspace's Twilio number, GrowthDesk rings the team's phone first. If nobody answers, or
there is no phone to ring, the caller hears a short message and gets one text. Every call goes in the contact's
call log. Harbourline Estates has it switched on; a manager changes it under **Workspace → Missed-call text-back**.

## How a call is handled

1. Twilio calls `POST /api/channels/hooks/twilio/voice` (Messaging service, Twilio signature checked).
2. Messaging asks the CRM what to do (`/internal/calls/incoming`). The workspace is the one whose **SMS number**
   was called: one Twilio number takes texts and calls.
3. **Ring:** Twilio dials the "ring this phone first" number for 20 seconds, with the business number as caller id.
   Then it calls `/twilio/voice/done` with `DialCallStatus`: `completed` means answered; anything else means missed.
4. **Missed:** the caller hears "Thanks for calling Harbourline Estates. Sorry, nobody can take your call right now.
   We'll send you a text message so we can help." Messaging reports the call to the CRM (`/internal/calls/completed`).
5. The CRM finds the contact by phone, or creates one (source "Phone call"), and logs the call. A missed call
   gets the text:
   > Hi {first_name}, sorry we missed your call to {workspace}. How can we help? Reply here and we'll get straight back to you.

## Rules for the text

- **Consent:** the call opens the 24-hour reply window, like a message they sent, so no consent record is needed.
  An opt-out still blocks it.
- **Texting hours apply.** A call at 23:00 is texted at 08:00 in the caller's time zone. A message someone writes
  at night is answered at once; a missed call isn't, so nobody gets a text they didn't ask for at midnight.
- **No repeats:** someone who calls again within 4 hours gets no second text. The call log says "Skipped".
- **Withheld numbers** are not filed: there is nobody to text.
- **Alerts:** each missed call sends a 📞 team alert (Telegram/Slack, as in Day 11) with a link to the contact.
- **In the thread:** the text appears in the contact's thread, sent by "Missed-call text-back". Their reply is an
  ordinary SMS, labelled by the AI.

## Trying it without a phone line

**Inbox → Simulate a customer message → Missed call**, with any phone number. This files the call as if Twilio had
reported it and opens the caller's thread with the text-back in it. On the demo, texts to made-up numbers are dry runs.

## Going live with Twilio

1. Buy or choose the number. On a trial account, verify the team's mobile under **Verified Caller IDs**: a trial
   can only dial verified numbers, and callers hear Twilio's trial announcement first.
2. The number must be the workspace's SMS channel address (`TWILIO_FROM_NUMBER` sets Harbourline's).
3. In the number's settings, set **A call comes in → Webhook → HTTP POST**
   `https://<PUBLIC_WEBHOOK_BASE_URL>/api/channels/hooks/twilio/voice`.
4. `TWILIO_AUTH_TOKEN` and `PUBLIC_WEBHOOK_BASE_URL` must be set, as for SMS. Without them the webhook answers 503.

API: `GET`/`PUT /api/crm/w/{ws}/calls/settings`, `GET /api/crm/w/{ws}/contacts/{id}/calls`, `POST /api/crm/w/{ws}/calls/simulate`.
