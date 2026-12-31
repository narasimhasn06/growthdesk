# ADR 0019: A pause says what happens to what waits, and a replay can't happen twice

Date: 31 Dec 2026 (Day 36). Status: accepted.

## Context

Job posts ask for a "war room" at launch: failed webhooks with replay, pause and resume for each automation, an incident log. "Pause" means different
things for a payment, a follow-up message and a chat reply, and a careless replay sends a message or books a payment twice.

## Decision

1. **Three kinds of pause: kept, held, left out.** Data that came from outside is kept and applied later. A journey is held, with its clock. A live reply or a
   scheduled report is left out, because a late one is worse than none.
2. **A first message that is over a day late isn't sent.** The resume says how many people that was, so somebody can write to them.
3. **A pause isn't a setting.** It stands next to the automation's own switch and always has a person and a reason.
4. **Anyone who works there may pause; a manager resumes.** Stopping is the safe direction. Day 28 made the same choice for the agents.
5. **A replay claims its row first:** a conditional update for a queue, a row lock while a hand-over is under way. Hand-overs carry one delivery id for all their tries.
6. **Incidents are found by a watcher that reads what is stored,** not by calls from every part. No part has to know about incidents, and a restart loses nothing.
7. **One open incident for each cause, one alert, closed by a person.** An alert for each failure teaches people to ignore alerts.

## Consequences

- An incident can open up to a minute late.
- A pause doesn't stop a message that is being sent at that moment.
- When a receiver takes a hand-over but its answer is lost, a replay reaches it twice. The delivery id lets it notice; GrowthDesk can't do more from its side.
- Deliveries pile up during a pause. A pause older than a day opens an incident, so that nobody forgets it.

## Alternatives considered

| Option | Why not |
| --- | --- |
| One switch for everything | A wrong price in one text would stop the payments too |
| Refuse webhooks while paused | Shopify gives up on an address that keeps failing, and the events are lost |
| Send everything that waited | "Thanks for your enquiry" three days later, and a burst of messages |
| Close an incident when nothing fails any more | The cause is never written down |
| A service such as PagerDuty | Another account and cost for one team; the alert could go there later |
