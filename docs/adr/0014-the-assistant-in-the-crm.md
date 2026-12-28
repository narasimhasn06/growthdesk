# ADR 0014: The assistant lives in the CRM, and the AI writes only its opening lines

Date: 28 Dec 2026 (Day 31). Status: accepted.

## Context

One of the jobs behind this project asks for a morning briefing and a reminder one hour before events. Both must come without anyone
being signed in, and a wrong number in a briefing is worse than a dull sentence.

## Decision

1. **In the CRM, not in the Python service.** The Python agents act only as a signed-in user (ADR 0007). The CRM has the facts, the
   workers and the way to the team already.
2. **Counted, then written.** The facts come from the same queries as the screens. The AI gets the counts and writes two or three
   sentences; a figure that it wasn't given throws them away.
3. **One row is the promise.** A unique row per workspace and day, and a mark on each event, are taken before sending. Failed and
   cut-off tries are repeated, so a message can come twice in a rare crash, but isn't lost.
4. **Team events are their own table.** A booking has a customer, a confirmation text and a free slot; a meeting has none of these.
5. **No outside calendar yet.**

## Consequences

- Late mornings are skipped: a briefing goes out up to four hours late.
- Everything depends on the service being awake; the free host needs a ping during the day.
- The number check can't tell a right number in the wrong place.

## Alternatives considered

| Option | Why not |
| --- | --- |
| A Python agent writes the whole briefing | Needs a user to act as, costs more, and every line would need checking |
| n8n or a cron job starts it | Another thing that has to run and hold a key; the CRM knows each workspace's hour |
| Google Calendar | A sign-in and a review by Google for a demo; the bookings are already here |
| A secret calendar address (iCal) | Repeating events and a request to an address someone types in; a step of its own |
