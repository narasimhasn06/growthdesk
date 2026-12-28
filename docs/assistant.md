# The executive assistant (Day 31)

The **Assistant** page tells the team what matters each morning and reminds it before every event. Both go to the team's Telegram
and Slack and to the alert recipients in Settings, never to a customer. Why it is built this way:
[ADR 0014](adr/0014-the-assistant-in-the-crm.md).

```
every minute ─▶ each workspace that has it on
                  ├─ events that start within the hour ─▶ take the row ─▶ send ─▶ Reminded
                  └─ briefing hour, today's not sent ──▶ take the day ─▶ count the facts ─▶ opening lines ─▶ send ─▶ Sent
```

## The briefing

| Part | From |
| --- | --- |
| Today | Booked customer bookings and team events of the day |
| Waiting for you | Conversations that need a person, unread ones, drafts to approve, new leads of three days without a message |
| Call first | The top three of the call list ([voice.md](voice.md)) |
| Yesterday | New leads, customers' messages, missed calls, bookings made, leads won |
| Shop | Orders and takings before refunds, variants low on stock; only for a workspace with a store |

All days are the workspace's own. The **opening lines** are written by the AI from counts and one clock time: no names, titles or
messages. If it is off, busy, over its hourly cap, or uses a figure it wasn't given, fixed rules write them, and the page says why.
The check finds an invented number, not a right number in the wrong place; the counted facts stand below it.

**When:** at its hour (7am, 5am to 12pm can be chosen), or up to four hours later if the service was asleep. After that, that day has
none. "Send briefing now" counts as today's: the scheduled one doesn't follow.

## Events and reminders

Bookings appear by themselves. Team events are meetings and deadlines that the team adds; everyone in the workspace sees them.
The reminder comes 15, 30, 60 (the default) or 120 minutes before. An event added later than that is announced within a minute.
A cancelled booking gets none; a moved event gets a new one.

| Chip | Meaning |
| --- | --- |
| Reminder to come | Not due yet, or being tried again |
| Reminded | At least one place got it |
| Reminder failed | Three tries failed, or it started before one worked |
| Nowhere to send the reminder | No Telegram, Slack or alert recipient is set up |
| No reminder | Reminders are off, or it started without one |

## Once, and tried again

A try first takes its row in the database, so two copies of the service don't both send. A failed or cut-off try is repeated, three
tries in all: the briefing after five minutes, a reminder after two. If the service dies between sending and noting it, the message
comes twice; that is better than not at all.

## Who may do what

| | Manager | Seat | Viewer | Claude (MCP) |
| --- | --- | --- | --- | --- |
| Read the page | yes | own customers only | yes | not a tool yet |
| See the last briefing | yes | no | yes | |
| Add an event | yes | yes | no | no |
| Change or delete an event | yes | its own | no | no |
| Settings, send now | yes | no | no | no |

## Good to know

- **The service has to be awake.** On Render's free plan it sleeps when nobody calls it; then nothing is sent until it wakes.
- **Outside calendars** (Google, Outlook) are not connected.
- All workspaces share one Telegram chat and one list of alert recipients, as all team alerts do.

## Endpoints and files

| Endpoint | Who |
| --- | --- |
| `GET /api/crm/w/{ws}/assistant` | members |
| `PUT …/assistant/settings`, `POST …/assistant/send` | managers |
| `POST …/events`, `PUT …/events/{id}`, `DELETE …/events/{id}` | managers; seats for their own |

`Assistant/BriefingRules.cs` and `ReminderRules.cs` hold the wording and the timing without a database; `BriefingService.cs`,
`BriefingWriter.cs` and `ReminderService.cs` do the work; `AssistantWorker.cs` looks every `Assistant:PollSeconds` (60; 0 = off).
