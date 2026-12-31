# War room (Day 36)

The page **War room** shows what is broken and lets the team act: replay what failed, pause an automation, and write down what happened.
Why it is built this way: [ADR 0019](adr/0019-a-pause-says-what-happens-to-what-waits.md).

## 1. Failed webhooks and the replay

| Shown as | What failed | What the replay does |
| --- | --- | --- |
| Shopify → GrowthDesk | A store delivery that could not be applied | Puts it back into its queue with six fresh tries |
| Razorpay → GrowthDesk | A payment delivery that could not be applied | The same |
| Access change → course site | An access grant or revoke that the provider didn't take | Sends the grant's state as it is now |
| Journey alert → automation | A "tell the team" step that n8n, Zapier or Make didn't take (last 7 days) | Sends the alert again |

**Tries again** means that the queue is still trying (after 1, 5 and 15 minutes, 1 and 4 hours). **Waits for you** means that it has stopped.

A replay never does something twice:

- A delivery goes back by one conditional update, so the second press of a double click finds nothing to do. The handlers check what is
  recorded already: an order, a refund or a payment counts once, however often its delivery is applied.
- A hand-over keeps its row locked until the other side has answered. A second replay is refused.
- When the other side took it but its answer was lost, a replay does reach it twice. Both carry the same `X-GrowthDesk-Delivery`,
  so the workflow can leave out the second one.
- A refused **message** to a customer can't be replayed here. Whether it should still go out is a decision for the inbox.

## 2. Pause and resume

| Kind | Automations | While paused | On resume |
| --- | --- | --- | --- |
| Kept | Store webhooks, payment webhooks | Stored and answered as always, not applied | Applied, oldest first |
| Held | Each journey | People keep their place, new leads join, nothing is sent; messages already written wait too | The clock goes on where it stopped |
| Left out | AI texter, menu bot, missed-call text, call list, briefing, reminders, finance report, weekly competitor reading | The team answers itself; nothing is sent | From now on; nothing is made up later |

For a journey, "the clock goes on" means:

- Someone who was in it before the pause gets the next step as much later as the pause was long.
- A lead who came during the pause gets the first message at once, if it isn't more than a day late. Otherwise they are left out.
- A message that was already written and is over a day late isn't sent.
- A birthday that is over isn't greeted.

The resume says how many people go on and how many were left out.

Pausing isn't switching off. Switching a journey off ends it for everybody in it; a pause keeps their place. The settings on the other
pages stay as they are. "Send now" and "Read them now" still work during a pause, because a person presses them. A paused bot keeps its threads: the
AI texter doesn't take them over. The AI agents have their own stop switch ([autonomy](autonomy.md)).

## 3. Incidents

An incident opens by itself for:

| Cause | When |
| --- | --- |
| Store or payment webhooks | a delivery failed for good (six tries) |
| Access changes, journey alerts | a hand-over failed |
| Messages | three or more were refused within an hour |
| A pause | it is older than a day |

There is one open incident for each cause. More failures are added to it, and the team is told once, by Telegram, Slack and email. If that fails it is
tried three times. The alert holds the name of the workspace, the cause and a link, and no customer's name. Replays, pauses and resumes are written into the incident.
A manager closes it with the cause. Something the machine can't see, such as a dead phone line, is written down by hand.

The watcher looks every minute (`WarRoom:PollSeconds`, 0 switches it off) at the last 24 hours. Failures from before Day 36 don't open incidents.

## 4. Who may do what

| | Manager | Seat | Viewer |
| --- | --- | --- | --- |
| Read | yes | yes | yes |
| Pause, write down an incident, add a note | yes | yes | no |
| Replay, resume, close | yes | no | no |

Claude's connector can only read. Everything is in the audit log.

## 5. Try it

On Northpaw Treats, **Make a sample failure** sends a refund whose order hasn't come, on its last try. It fails for good and opens an incident; then its order
arrives, so the replay works. It goes through the real queue and handlers.

## 6. The files

| File | What it does |
| --- | --- |
| `WarRoom/PauseRules.cs`, `PauseService.cs` | The automations, what a pause does, pause and resume under a lock |
| `WarRoom/ReplayService.cs` | What failed, and trying it again |
| `WarRoom/IncidentRules.cs`, `IncidentWatcher.cs` | What counts as an incident, finding it, the alert, the worker |
| `Endpoints/WarRoomEndpoints.cs` | `/api/crm/w/{ws}/war-room…` |
| `web/src/pages/WarRoomPage.tsx`, `components/Incidents.tsx` | The page |

Tables: `automation_pauses`, `incidents`, `incident_notes`, `incident_failures`. New columns: `workspaces.Paused`, `journeys.PausedAt`, `commerce_events.FailedAt`.
