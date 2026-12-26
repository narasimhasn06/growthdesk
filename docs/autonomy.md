# Autonomy and the stop switch (Day 28)

On the **Agents** page, "What the agents may do" sets how far each agent may go and stops them all. Why it is built this way:
[ADR 0011](adr/0011-autonomy-and-the-stop-switch.md).

```
task ─▶ agent team ─▶ checker ─▶ answer
                                   └─▶ rules: is there something to do? ─▶ the agent's level
                                          Acts alone ─▶ done at once, as the user who gave the task
                                          Asks first ─▶ waits on the page ─▶ Approve: done as the person who approved
                                          Only reads ─▶ a line in the log
```

## What each agent can do

| Agent | When | What it does |
| --- | --- | --- |
| Triage | customers are waiting without a suggested reply, and don't need a person | Asks the inbox AI to write one, for up to 5 customers. The replies wait for approval as always |
| Research | the documents don't answer the question | Tells the team which question |
| Reporting | it made a report | Sends it to the team: Telegram and Slack get the text, the email also has the numbers |

Triage asks for the same customer once a day at most, and not at all when suggested replies are off on the AI page.
The team's places are the ones all team alerts use (`TELEGRAM_ALERT_CHAT_ID`, the Slack webhook, the alert recipients in
Settings).

## Who may do what

| | Manager | Seat | Viewer |
| --- | --- | --- | --- |
| Change a level | yes | no | no |
| Approve or decline | yes | its own tasks | no |
| Stop the agents | yes | yes | no |
| Start them again | yes | no | no |

## What an action's status means

| Status | Meaning |
| --- | --- |
| Waits for a yes | Nothing has been done |
| Done, Failed | The line below says what happened |
| Declined | Someone said no; that is final |
| Expired | Nobody answered within 24 hours |
| Stopped | The switch was used while it was being done: it may have happened in part |
| Unknown | The service was cut off while doing it |

## The switch

It cancels the running task (status **Stopped**), and blocks new tasks and approvals until a manager starts the agents
again. It is for the agent team of one workspace. The inbox's suggestions, the texter, the journeys and the voice agent have
their own settings, and "Ask the documents" keeps working.

## Alerts

The team gets a message by Telegram, Slack and email when a task fails in full or in part, when an action done alone fails, and when someone uses the
switch. A busy AI model is no failure: the facts are shown without prose. A service restart sends no alert; the run shows
Interrupted. If the alert can't be sent, the run's log says so.

## The files

| File | What it does |
| --- | --- |
| `app/control.py` | The levels, the switch and their endpoints |
| `app/actions.py` | Which action a result calls for, doing it, approve and decline |
| `app/runs.py` | Ends a run when the switch is used; sends the alert |
| `app/crm.py` | `WRITES`: the only two things the agents can make the CRM do |
| `app/migrations/004_control.sql` | `agents.controls`, `agents.control_log`, `agents.actions` |
| `services/crm/…/Endpoints/AgentEndpoints.cs` | The message to the team |
| `web/src/components/AgentControl.tsx`, `AgentTeam.tsx` | The page |

## Endpoints

| Endpoint | Who |
| --- | --- |
| `GET /api/agents/w/{ws}/control` | members |
| `PUT …/control/levels/{agent}` `{ "level": "alone" \| "ask" \| "never" }` | managers |
| `POST …/control/stop` | managers and seats |
| `POST …/control/start` | managers |
| `POST …/actions/{id}/approve`, `…/decline` | managers; seats for their own tasks |
| `POST /api/crm/w/{ws}/agents/notice` | managers and seats |
