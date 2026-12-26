# ADR 0011: Three levels for each agent, and one switch that stops them

Date: 26 Dec 2026 (Day 28). Status: accepted.

## Context

Until now the agents only read (ADR 0009). The jobs behind this project ask for agents that act, with a say in how far each
one may go, a way to stop them at once, and an alert when something fails.

## Decision

1. Three **actions**, one for each specialist: ask the inbox AI for missing suggested replies, tell the team that the
   documents don't answer a question, send the report to the team. **None writes to a customer**; ADR 0004 stands.
2. **Rules choose the action, not the model.** The CRM client can write to exactly two addresses and refuses any other, so
   a trick inside a customer's message can't make an agent do something new.
3. A **level** for each agent and workspace: acts alone, asks first, only reads. It starts at "asks first", and only a manager
   changes it. A text the checker couldn't check always asks first.
4. A yes is carried out **as the person who said it**, with what was shown to them, once, within 24 hours.
5. **One switch** for each workspace. It cancels the running task, blocks new tasks and approvals, and is read again after
   every step and before every write. A seat may stop; only a manager starts again.
6. The **team is told** (Telegram, Slack, email) when a task fails in full or in part, when an action done alone fails, and when the
   switch is used. The alert leaves out the task's text, because a user may have typed a name into it.

## Consequences

- With "acts alone", every report that is asked for goes to the team.
- Alerts go through the CRM as the user. If the CRM is down or the sign-in has just run out, the alert can't leave; the run's
  log says so.
- A write that has already left when the switch is used can't be called back. The action is then marked Stopped, "may have
  happened in part".

## Alternatives considered

| Option | Why not |
| --- | --- |
| LangGraph's own pause (`interrupt`), as ADR 0009 expected | The paused run would continue with the sign-in of the person who started it, which ends after 15 minutes. It also needs one more package that stores the whole state, with customers' names |
| The model calls the actions as tools | It would decide what is done; here it only words things |
| Let an agent approve replies to customers | The replies are the one place where a mistake reaches a customer |
| A switch for the whole platform | Each business decides for itself; the Render service can be suspended for everything at once |
| The agents service calls the Messaging service with the internal key | It would then act without a user, which ADR 0007 rules out |
