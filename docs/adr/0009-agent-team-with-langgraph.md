# ADR 0009: A manager and three specialists in LangGraph, that can only read

Date: 23 Dec 2026 (Day 26). Status: accepted.

## Context

Several of the jobs behind this project ask for a manager agent that hands work to specialists, with a log of what each
one did. An agent that reads customers' messages also reads whatever a stranger writes into them, so what it is able to
do matters more than how it is told to behave.

## Decision

1. The team is one **LangGraph** graph: a manager node, three specialists (triage, research, reporting) and a writer. The
   manager chooses the next node, sees the result, and chooses again until it says "finish".
2. **The agents can only read.** The service's CRM client has a `get` and no `post`. Acting comes on Day 28, with
   permission levels, after the checker of Day 27.
3. They read as the signed-in user, so workspace membership and a seat's narrower view hold without new rules. A seat sees
   only its own runs, because a manager's run may name customers the seat can't see.
4. **Code decides, the model words it.** The order of the inbox and every number come from plain functions. A text with a
   figure that isn't in its facts is held back and the facts are shown.
5. Customers' names, emails, phone numbers and links are taken out before a message goes to the model. It sees
   "Customer 2"; the name is put back on the page.
6. Every action is a row in `agents.run_steps`, written when it happens, with its tokens, cost and time.
7. A run works in the background and the page asks for it every two seconds. Limits: 4 hand-offs, 4 minutes, one run at a
   time for each workspace, and the service's hourly cap on AI calls.
8. With AI off or busy, keyword rules choose the specialists and the facts are shown without prose.

## Consequences

- LangGraph brings about 20 packages and some 70 MB of memory; the service stays around 115 MB of Render's 512 MB.
- A run dies with the process. It is marked Interrupted, and has to be started again. Nothing is half done, as nothing is
  changed.
- A name the user types into a task does go to the model; only emails and phone numbers are masked there.
- Runs are deleted after 30 days, when the next one starts, because they contain customers' names.

## Alternatives considered

| Option | Why not |
| --- | --- |
| A plain loop without LangGraph | Would do for today; the jobs ask for LangGraph, and Day 28's "ask first" pauses are built into it |
| CrewAI or AutoGen | More happens out of sight; harder to log every action and to test |
| The model calls the tools itself | It would choose which data to read and in which order; here that stays in code |
| LangSmith for the log | One more service that receives customer text; it is switched off in the Dockerfile |
| A job queue (Celery, Redis) | Another service to run for tasks that take half a minute |
