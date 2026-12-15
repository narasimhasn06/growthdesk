# ADR 0002: Consent and texting hours live in the CRM service

Status: accepted (Day 5)

## Context
The plan put consent and quiet hours in the messaging service. But consent belongs to a contact, contacts live
in the CRM service, and decision 3 of ADR 0001 says no service reads another's tables. Every message the
inbox (Day 6), journeys (Day 9), the AI texter (Day 11) and missed-call text-back (Day 12) send must pass the
same check.

## Decision
1. Consent records, the contact's time zone, the workspace's texting hours and the send check (SendPolicy) live in
   the CRM service, next to the contact and inside the same workspace tenancy.
2. Every outgoing message goes through the CRM outbox (`outbound_messages`). The deferred-send worker checks
   consent and texting hours again at send time, then hands the message to a sender.
3. Day 5 ships a dry-run sender. Day 6 adds the real senders (Brevo, Twilio, Meta Cloud API, reached through the
   messaging service over HTTP) behind the same
   `IOutboundSender` interface, and inbound STOP messages call the same opt-out code.
4. Lead scores are stored on the lead; the AI only writes the one-line reason, never the score.

## Consequences
- One place answers "may we send this now?", so no channel can skip it.
- The messaging service keeps alerts and, from Day 6, the provider integrations and webhooks.
- The send worker runs in the CRM service; if sending volume grows, it can move to its own worker process
  without changing the rules.
