# The agent team (Day 26)

Give the team a task on the **Agents** page, such as "Weekly report, and who is waiting in the inbox?". A manager hands it
to the right specialists and writes one answer from what they bring back. Why it is built this way:
[ADR 0009](adr/0009-agent-team-with-langgraph.md).

```
task ─▶ manager ─▶ triage     reads the open inbox: who comes first, and why
           ▲  ├──▶ research   looks up a question in the documents (Day 25)
           │  └──▶ reporting  reads the dashboard's numbers
           └────── each result goes back to the manager, until it says "finish" ─▶ one answer ─▶ checker
```

**The team only reads while it works.** What an agent does with the result, alone or after a yes, comes after the checker
(Day 28, [autonomy.md](autonomy.md)). Day 27: a second model compares everything they wrote with the
facts before it is shown ([checker.md](checker.md)).

## The files

| File | What it does |
| --- | --- |
| `app/team.py` | The LangGraph graph: the manager, the specialists, the prompts, the checks |
| `app/checker.py` | Day 27: the second model, and how its answer is read |
| `app/specialists.py` | The rules without AI: the order of the inbox, the report's numbers, taking names out |
| `app/actions.py`, `app/control.py` | Day 28: what the agents may do, and the stop switch |
| `app/runs.py` | The endpoints, the background work and the log |
| `app/migrations/002_agent_runs.sql` | The tables `agents.runs` and `agents.run_steps` |
| `tests/test_team.py` | The tests, with a fake CRM and a scripted model |

## LangGraph in five lines, for a .NET developer

- A **graph** is a small state machine: nodes are methods, edges say which one runs next.
- The **state** (`State`) is a typed dictionary handed from node to node. A node returns only what it changes.
- `Annotated[list, operator.add]` on a field means "append what a node returns", not "replace".
- **`Command(goto="triage", update={…})`** is how the manager says "go there, and add this".
- The **context** (`Job`) is what stays the same in a run, like a scoped service: the user, the workspace, the log.

## What each agent may do

| Agent | Reads | Its own rule (no AI) | What the AI adds |
| --- | --- | --- | --- |
| Manager | the task and the results | keywords choose the specialists | chooses who works next; writes the final answer |
| Triage | up to 200 open conversations | needs a person, then urgent, then the longest wait; the first 10 | a next step for each, and a summary |
| Research | the workspace's documents | the closest passages | an answer that names its passages |
| Reporting | the dashboard, 7, 30 or 90 days | the numbers, labelled | three to five sentences |

A text is **held back** when it has a figure that isn't in the facts, a link or an email address. The facts are shown.

## The log

"What each agent did" lists every action with its tokens, cost and time: **Decided**, **Read**, **Asked the AI**,
**Held back**, **Failed**, **Finished**, the checker's **Passed**, and Day 28's **Asks first**, **Acts alone**, **Not allowed**,
**Approved**, **Declined**, **Did it**, **Stopped** and **Alert**. The rows are written as they happen, so a run that breaks still has its story.

| Status | Meaning |
| --- | --- |
| Running | Working; the page refreshes by itself |
| Done | At least one specialist did its part |
| Failed | None could, or it took longer than 4 minutes |
| Interrupted | The service restarted; start the task again |
| Stopped | Someone used the stop switch |

## Limits

- 4 hand-offs a task: triage and reporting once each, research twice. One task at a time for each workspace.
- A task takes about 4 to 11 AI calls, inside the service's hourly cap (`AI_CALLS_PER_HOUR`, 60).
- Tasks are 5 to 500 characters. Runs are kept for 30 days.
- The figure check finds wrong numbers, the checker wrong words. Neither finds everything.

## Endpoints

| Endpoint | Who |
| --- | --- |
| `POST /api/agents/w/{ws}/runs` `{ "task": "…" }` → 202 with the run's id | managers and seats |
| `GET …/runs`, `GET …/runs/{id}` | managers and viewers see all; a seat sees its own |
