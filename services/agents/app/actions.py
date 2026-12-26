"""Day 28: what the agents can do besides reading, and who says yes.

There are three actions, none of which reaches a customer. Rules choose them from a run's checked results, never the
model. What happens next depends on the agent's level (control.py):

    alone -> done at once, as the user who started the task
    ask   -> a row that waits for a yes on the page, and is then done as the person who said yes
    never -> only noted in the log

A text the checker couldn't look at is never sent alone. A yes is possible for a day: after that the inbox and the
numbers are others.
"""

import logging
from dataclasses import dataclass, field
from uuid import UUID

from fastapi import APIRouter, Request
from psycopg.types.json import Jsonb

from .auth import User
from .control import STOPPED, Control, name_of
from .crm import CrmClient, Workspace
from .db import Database
from .deps import CurrentUser, CurrentWorkspace
from .errors import Problem
from .specialists import EMAIL_OR_LINK

log = logging.getLogger("agents.actions")
router = APIRouter(prefix="/api/agents/w/{ws}/actions")

MAX_DRAFTS = 5  # replies asked for by one action: each costs the inbox one or two AI calls
# What the page shows for a row: a yes is possible for a day, and nothing works for ten minutes
SHOWN_STATUS = (
    "CASE WHEN a.status = 'Waiting' AND a.created_at < now() - interval '24 hours' THEN 'Expired' "
    "WHEN a.status = 'Working' AND a.decided_at < now() - interval '10 minutes' THEN 'Unknown' ELSE a.status END"
)


@dataclass(frozen=True)
class Proposal:
    agent: str
    kind: str
    label: str
    payload: dict = field(default_factory=dict)
    alone: bool = True  # False: a person has to look first, whatever the level says


def propose(results: list[dict], checked: str | None) -> list[Proposal]:
    """The actions that a run's results call for."""
    found = []
    for r in results:
        if r["failed"]:
            continue
        if r["agent"] == "triage" and r.get("drafts"):
            some = r["drafts"][:MAX_DRAFTS]
            found.append(Proposal("triage", "drafts", _drafts_label(some), {"conversations": some}))
        elif r["agent"] == "research" and not r["sources"] and not EMAIL_OR_LINK.search(r["instruction"]):
            question = r["instruction"][:300]
            text = f"The documents don't answer this question: \u201c{question}\u201d Add a document if they should."
            found.append(Proposal("research", "gap", f"Tell the team: {text}", {
                "text": text, "subject": "A question the documents don't answer", "body": text}))
        elif r["agent"] == "reporting":
            by_ai = bool(r["text"]) and "text" in r["check"]["parts"]
            days = next(f["value"] for f in r["facts"] if f["label"] == "Period")
            numbers = "\n".join(f"{f['label']}: {f['value']}" for f in r["facts"])
            payload = {
                # Telegram and Slack get the text; without one, the numbers
                "text": f"Report, {days}. {r['text']}" if by_ai else f"Report:\n{numbers}",
                "subject": f"Report, {days}",
                "body": f"{r['text']}\n\n{numbers}" if by_ai else numbers,
            }
            sure = not by_ai or checked in ("Passed", "Corrected")
            found.append(Proposal("reporting", "report", f"Send this report ({days}) to the team", payload, sure))
    return found


def _drafts_label(some: list[dict]) -> str:
    names = ", ".join(d["name"] for d in some)
    return f"Ask the inbox AI to write a suggested reply for {len(some)} customer{'s' * (len(some) > 1)}: {names}"


class Actions:
    def __init__(self, db: Database, crm: CrmClient, control: Control):
        self._db = db
        self._crm = crm
        self._control = control

    async def handle(self, run_id: UUID, workspace: Workspace, user: User, correlation_id: str, out: dict, log_step
                     ) -> list[str]:
        """Does, offers or skips what a run's results call for. Returns what went wrong, for the alert."""
        wrong = []
        levels = (await self._control.state(workspace.slug)).levels
        for p in propose(out["results"], out["checked"]):
            level = levels[p.agent]
            if level == "never":
                await log_step(p.agent, "Not allowed", f"{p.label}. This agent only reads.")
                continue
            if p.kind == "drafts":
                try:
                    p, why_not = await self._still_needed(p, workspace, user, correlation_id)
                except Problem as e:
                    await log_step(p.agent, "Failed", f"The inbox AI's settings: {e}")
                    wrong.append(f"Triage couldn't read the inbox AI's settings: {e}")
                    continue
                await log_step("triage", "Read", f"The inbox AI's settings{why_not}")
                if p is None:
                    continue
            if level == "ask" or not p.alone:
                await self._add(run_id, workspace, p, "Waiting")
                why = "" if level == "ask" else " (it acts alone, but the checker couldn't check this text)"
                await log_step(p.agent, "Asks first", f"{p.label}{why}")
                continue
            action_id = await self._add(run_id, workspace, p, "Working")
            await log_step(p.agent, "Acts alone", p.label)
            ok, result = await self._do(p.kind, p.payload, workspace, user, correlation_id)
            await self._close(action_id, ok, result)
            await log_step(p.agent, "Did it" if ok else "Failed", result)
            if not ok:
                wrong.append(f"{p.agent.capitalize()} couldn't act: {result}")
        return wrong

    async def _still_needed(self, p: Proposal, workspace: Workspace, user: User, correlation_id: str
                            ) -> tuple[Proposal | None, str]:
        """Leaves out the customers a reply was already asked for today. None, and why, when nothing is left to ask or
        when the inbox's suggestions are off: then asking would cost AI calls and bring no reply."""
        ai = await self._crm.get(workspace.slug, "/ai", user, correlation_id)
        if not (ai["enabled"] and ai["suggestReplies"]):
            return None, ": suggested replies are off there, so none is asked for"
        async with self._db.connection() as conn:
            cur = await conn.execute(
                "SELECT c->>'id' AS id FROM agents.actions a, jsonb_array_elements(a.payload->'conversations') c "
                "WHERE a.workspace = %s AND a.kind = 'drafts' AND a.status = 'Done' "
                "AND a.decided_at > now() - interval '24 hours'",
                (workspace.slug,),
            )
            asked = {r["id"] for r in await cur.fetchall()}
        some = [d for d in p.payload["conversations"] if d["id"] not in asked]
        if not some:
            return None, ": these replies were already asked for today"
        return Proposal(p.agent, p.kind, _drafts_label(some), {"conversations": some}), ""

    async def _add(self, run_id: UUID, workspace: Workspace, p: Proposal, status: str) -> UUID:
        async with self._db.connection() as conn:
            cur = await conn.execute(
                "INSERT INTO agents.actions (run_id, workspace, agent, kind, label, payload, status, decided_at) "
                "VALUES (%s, %s, %s, %s, %s, %s, %s, CASE WHEN %s THEN now() END) RETURNING id",
                (run_id, workspace.slug, p.agent, p.kind, p.label, Jsonb(p.payload), status, status == "Working"),
            )
            return (await cur.fetchone())["id"]

    async def _close(self, action_id: UUID, ok: bool, result: str) -> None:
        async with self._db.connection() as conn:
            await conn.execute(
                "UPDATE agents.actions SET status = %s, result = %s WHERE id = %s",
                ("Done" if ok else "Failed", result, action_id),
            )

    # ---- doing it. The switch is read right before every single write ----

    async def _do(self, kind: str, payload: dict, workspace: Workspace, user: User, correlation_id: str
                  ) -> tuple[bool, str]:
        if kind != "drafts":
            return await self.tell(workspace, user, correlation_id, **payload)
        done, wanted = 0, payload["conversations"]
        for d in wanted:
            if await self._control.stopped(workspace.slug):
                return False, f"Stopped after {done} of {len(wanted)}."
            try:
                res = await self._crm.post(
                    workspace.slug, f"/inbox/conversations/{d['id']}/analyze", user, correlation_id)
            except Problem as e:
                return False, f"{e} Asked for {done} of {len(wanted)}."
            if not res["queued"]:
                return False, f"The inbox AI has too much waiting. Asked for {done} of {len(wanted)}."
            done += 1
        return True, f"Asked for {done}. The replies wait for approval in the inbox in about a minute."

    async def tell(self, workspace: Workspace, user: User, correlation_id: str, text: str, subject: str = "",
                   body: str = "", even_stopped: bool = False) -> tuple[bool, str]:
        """A message to the team, by the CRM. An email goes with it when there is a subject."""
        if not even_stopped and await self._control.stopped(workspace.slug):
            return False, "Stopped before anything was sent."
        try:
            res = await self._crm.post(workspace.slug, "/agents/notice", user, correlation_id,
                                       {"text": text, "subject": subject, "body": body})
        except Problem as e:
            return False, str(e)
        places = {"Telegram": res["telegram"], "Slack": res["slack"], "Email": res["email"]}
        sent = [name for name, state in places.items() if state == "Sent"]
        failed = [f"{name}: {state}" for name, state in places.items() if state.startswith("Failed")]
        if not sent:
            return False, "; ".join(failed) or "Nobody was told: no Telegram, Slack or email is set up for the team."
        return True, f"Sent by {', '.join(sent)}.{' ' + '; '.join(failed) if failed else ''}"

    # ---- a person's yes or no ----

    async def decide(self, action_id: UUID, yes: bool, workspace: Workspace, user: User, correlation_id: str) -> None:
        async with self._db.connection() as conn:
            if yes and await self._control.stopped(workspace.slug, conn):
                raise Problem(409, STOPPED)
            # One statement finds and takes it, so two people pressing at once can't do it twice
            cur = await conn.execute(
                "UPDATE agents.actions a SET status = %s, decided_by = %s, decided_at = now() FROM agents.runs r "  # noqa: S608
                f"WHERE a.id = %s AND a.workspace = %s AND {SHOWN_STATUS} = 'Waiting' "
                "AND r.id = a.run_id AND (%s OR r.started_by = %s) RETURNING a.run_id, a.agent, a.kind, a.payload, "
                "a.label",
                ("Working" if yes else "Declined", name_of(user), action_id, workspace.slug,
                 workspace.my_role != "Seat", user.id),
            )
            row = await cur.fetchone()
            if row is None:
                raise Problem(409, "This isn't waiting for an answer any more. Reload the page.")
            await _step(conn, row, "Approved" if yes else "Declined", f"{name_of(user)}: {row['label']}")
        if not yes:
            return
        ok, result = False, "Something went wrong while it was being done."
        try:
            ok, result = await self._do(row["kind"], row["payload"], workspace, user, correlation_id)
        finally:
            await self._close(action_id, ok, result)
            async with self._db.connection() as conn:
                await _step(conn, row, "Did it" if ok else "Failed", result)

    async def of(self, run_id: UUID) -> list[dict]:
        async with self._db.connection() as conn:
            cur = await conn.execute(
                f"SELECT a.*, {SHOWN_STATUS} AS shown FROM agents.actions a "  # noqa: S608
                "WHERE a.run_id = %s ORDER BY a.created_at",
                (run_id,),
            )
            rows = await cur.fetchall()
        return [
            {"id": a["id"], "agent": a["agent"], "label": a["label"], "status": a["shown"], "result": a["result"],
             "preview": a["payload"].get("body") or a["payload"].get("text"),
             "decidedBy": a["decided_by"], "decidedAt": a["decided_at"]}
            for a in rows
        ]


async def _step(conn, row: dict, action: str, detail: str) -> None:
    """A person's decision goes into the run's own log, after the run itself has ended."""
    await conn.execute(
        "INSERT INTO agents.run_steps (run_id, agent, action, detail) VALUES (%s, %s, %s, %s)",
        (row["run_id"], row["agent"], action, detail[:1000]),
    )


# ---- endpoints ----


async def _decide(yes: bool, action_id: UUID, workspace: Workspace, user: User, request: Request) -> dict:
    if not workspace.can_edit:
        raise Problem(403, "Your role in this workspace is read-only, so you can't decide this.")
    await request.app.state.actions.decide(action_id, yes, workspace, user, request.state.correlation_id)
    return {"ok": True}


@router.post("/{action_id}/approve")
async def approve(action_id: UUID, workspace: CurrentWorkspace, user: CurrentUser, request: Request):
    return await _decide(True, action_id, workspace, user, request)


@router.post("/{action_id}/decline")
async def decline(action_id: UUID, workspace: CurrentWorkspace, user: CurrentUser, request: Request):
    return await _decide(False, action_id, workspace, user, request)
