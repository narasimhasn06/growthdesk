# The executive assistant (Days 31 and 32)

The **Assistant** page tells the team what matters each morning and reminds it before every event. Both go to the team's Telegram
and Slack and to the alert recipients in Settings, never to a customer. Why it is built this way:
[ADR 0014](adr/0014-the-assistant-in-the-crm.md) and, for voice notes and the finance report, [ADR 0015](adr/0015-voice-notes-and-the-books.md).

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

## Voice notes to Asana (Day 32)

```
voice note in the team's Telegram chat ─▶ Messaging (webhook) ─▶ CRM saves it ─▶ worker: fetch ─▶ Gemini ─▶ Asana ─▶ the bot answers
```

- **Whose:** only notes from the chat in `TELEGRAM_ALERT_CHAT_ID`. All others stay customers' messages in the inbox, and so do the
  team's while Asana isn't connected.
- **One note, one task,** up to 3 minutes, in the project of `ASANA_PROJECT_ID`, for the owner of the token. Several requests in one note
  become one task with a list.
- **The date:** Gemini reads it off a calendar in the prompt. One that has passed, is over a year away or can't be read is left out,
  and the answer says so. The answer always shows the date; check it there.
- **Kept:** the text and the task. The recording is fetched once more only if a try fails before it was heard, and is never stored.
- **Tries:** three, three minutes apart, each going on where the last one stopped. Before a second try makes a task, it looks in Asana
  for one from this note. A wrong token or project isn't tried again. In the end there is always one answer.

## The weekly finance report (Day 32)

| Part | From Zoho Books |
| --- | --- |
| Last week, and the week before | Invoices by date (no drafts, no void ones), customer payments, expenses |
| Most spent on | The three largest expense accounts of the week |
| Overdue; due in the next 7 days | Sent invoices with something left to pay, as of today |
| Still to be paid | All of them together |

Monday at 8am in the workspace's time (day and hour can be chosen), about the last Monday to Sunday. If the service was asleep, any
time later that day. Amounts are in the books' own currency. **Not in it:** bills, credit notes, refunds, bank balances and taxes as
such. Fixed rules write every sentence. Telegram and Slack get totals; customers' names are in the email and on the page.

If the books can't be read, there is no report rather than half of one: three tries, five minutes apart, then the team is told why.

**To connect:** Client ID and secret of a Self Client in `.env`, then `node scripts/zoho-connect.mjs`. `node scripts/zoho-sample.mjs`
fills an empty test organisation with made-up records.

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
| Finance report and voice notes, reading too | yes | no | no | no |

## Good to know

- **The service has to be awake.** On Render's free plan it sleeps when nobody calls it; then nothing is sent until it wakes.
- **Outside calendars** (Google, Outlook) are not connected.
- All workspaces share one Telegram chat and one list of alert recipients, as all team alerts do.

- **One workspace** has the books and the voice notes: Harbourline, or the one in `Zoho__Workspace` and `Asana__Workspace`.

## Endpoints and files

| Endpoint | Who |
| --- | --- |
| `GET /api/crm/w/{ws}/assistant` | members |
| `PUT …/assistant/settings`, `POST …/assistant/send` | managers |
| `GET`, `PUT …/assistant/finance`, `POST …/assistant/finance/send`, `GET …/assistant/voice` | managers |
| `POST /internal/assistant/voice` (CRM), `POST /internal/telegram/file` (Messaging) | the services, with the shared key |
| `POST …/events`, `PUT …/events/{id}`, `DELETE …/events/{id}` | managers; seats for their own |

`Assistant/BriefingRules.cs` and `ReminderRules.cs` hold the wording and the timing without a database; `BriefingService.cs`,
`BriefingWriter.cs` and `ReminderService.cs` do the work; `AssistantWorker.cs` looks every `Assistant:PollSeconds` (60; 0 = off).
Day 32: `Finance/` (rules, Zoho Books client, service) and `Voice/` (rules, reader, Asana client, worker, every `Voice:PollSeconds`, 30).
