# ADR 0005: Journeys run in the CRM; n8n tells the team

Date: 15 Dec 2026 (Day 9). Status: accepted.

## Context

The plan said "stage-triggered journeys in n8n". The Upwork posts behind GrowthDesk (#3, #6, #10) ask for
speed-to-lead texts, nurture sequences after a stage change, birthday and review messages, and WhatsApp follow-ups
that respect opt-outs. Every one of those messages must pass the Day 5 send check (consent per channel, one STOP stops
everything, texting hours in the contact's time zone) and the Day 6 reply window, and must show in the contact's
conversation.

## Decision

1. Journeys (trigger, timed steps, stop rules) are rows in the CRM and run in a CRM worker every 15 seconds. Each
   message step goes through the same send check and outbox as a reply from the team, so a journey can never message
   someone who opted out, and texts wait for texting hours instead of going out at night.
2. Enrolment reads `lead_stage_changes`, so every way a lead arrives or moves (web form, Zillow, Meta, API, the
   pipeline board) starts the same journeys with no extra code in each path. CSV imports and the demo seed never do.
3. Each event enrols once (unique journey + trigger key), and only events after a journey was switched on count.
4. A journey stops when the person replies (a person takes over), opts out, or the lead moves on.
5. "Tell the team" steps post a small JSON notice (first name, lead, stage, owner, link) to an n8n webhook with a
   shared header key. The "GrowthDesk journey alerts" workflow emails the owner; a client can add Slack, Telegram or a
   task in their own tools there without a code change.
6. WhatsApp steps name an approved template. Inside the 24-hour window the text goes as written; outside it the
   template is sent with its values, as Meta requires.

## Consequences

- Journeys are tested like the rest of the CRM (pinned clock, real database) and visible on the Journeys page and the
  contact page, with the reason each one stopped.
- n8n stays the place for team-side automation that differs per client; customer-facing messages stay behind one
  send check.
- The same journeys can be rebuilt in Zapier and Make for the Phase 3 comparison by listening to the same notice.
