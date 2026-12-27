"""Day 29: how the agents are doing, counted from what people did with their work. No AI here.

Three sources: the runs' own log (failed, held back, cost), the actions (approved or declined), and the CRM, which says
for each suggested reply whether it was used and whether the customer then answered, booked or bought. The CRM counts
each of those once, for the last AI reply before it: what came after a reply, not what it caused (ADR 0012).
"""

from datetime import datetime, timedelta

from fastapi import APIRouter, Request

from .actions import SHOWN_STATUS
from .auth import User
from .crm import CrmClient, Workspace
from .db import Database
from .deps import CurrentUser, CurrentWorkspace
from .evaluation import log as prompt_log
from .runs import VISIBLE
from .team import SPECIALISTS

router = APIRouter(prefix="/api/agents/w/{ws}")

AGENTS = ("manager", *SPECIALISTS)
FEW = 5  # below this many judged pieces of work a percentage says nothing
DRAFT_WAIT = timedelta(minutes=30)  # a suggested reply made this soon after triage asked for one is triage's
# Which agent a checker's objection is about, from how the log words it (team.py, _place)
OBJECTION = (
    "CASE WHEN s.detail LIKE 'Next step for %%' OR s.detail LIKE 'Label of %%' OR s.detail LIKE 'Triage%%' "
    "THEN 'triage' WHEN s.detail LIKE 'Research%%' THEN 'research' WHEN s.detail LIKE 'Reporting%%' THEN 'reporting' "
    "ELSE 'manager' END"
)


def rate(good: int, judged: int) -> int | None:
    return round(100 * good / judged) if judged >= FEW else None


def replies(rows: list[dict]) -> dict:
    """The way of the suggested replies, from written to sold."""

    def having(*statuses: str) -> int:
        return sum(r["status"] in statuses for r in rows)

    used = having("Approved", "Edited")
    judged = used + having("Rejected", "HeldBack")  # one that a newer message replaced was judged by nobody
    return {
        "written": len(rows), "heldBack": having("HeldBack"), "waiting": having("Pending"),
        "replaced": having("Superseded"), "rejected": having("Rejected"),
        "asWritten": having("Approved"), "edited": having("Edited"), "usedPercent": rate(used, judged),
        "sent": sum(r["sent"] for r in rows), "answered": sum(r["answered"] for r in rows),
        "bookings": sum(r["bookings"] for r in rows), "won": sum(r["won"] for r in rows),
        "wonValue": sum(r["wonValue"] for r in rows),
    }


def by_triage(rows: list[dict], asked: list[dict]) -> tuple[list[dict], list[dict]]:
    """Splits the replies: those triage asked for, and those the inbox AI wrote by itself."""
    times: dict[str, list[datetime]] = {}
    for a in asked:
        times.setdefault(a["conversation"], []).append(a["at"])
    mine, others = [], []
    for r in rows:
        at = datetime.fromisoformat(r["createdAt"])
        hers = any(t <= at <= t + DRAFT_WAIT for t in times.get(r["conversationId"], []))
        (mine if hers else others).append(r)
    return mine, others


class Scores:
    def __init__(self, db: Database, crm: CrmClient):
        self._db = db
        self._crm = crm

    async def read(self, workspace: Workspace, user: User, correlation_id: str, days: int) -> dict:
        outcomes = await self._crm.get(workspace.slug, "/agents/outcomes", user, correlation_id, days=days)
        mine = (workspace.slug, workspace.my_role != "Seat", user.id)  # as in runs.py: a seat sees its own runs only
        async with self._db.connection() as conn:
            cur = await conn.execute(
                f"SELECT CASE WHEN s.agent = 'checker' AND s.action = 'Held back' THEN {OBJECTION} ELSE s.agent END "  # noqa: S608
                "       AS agent, "
                "       count(DISTINCT s.run_id) FILTER (WHERE s.agent <> 'checker') AS tasks, "
                "       count(DISTINCT s.run_id) FILTER (WHERE s.action = 'Failed') AS failed, "
                "       count(DISTINCT s.run_id) FILTER (WHERE s.action = 'Held back') AS held_back, "
                "       sum(s.cost_usd)::float8 AS cost "
                f"FROM agents.run_steps s JOIN agents.runs r ON r.id = s.run_id WHERE {VISIBLE} "
                "AND r.started_at > now() - make_interval(days => %s) GROUP BY 1",
                (*mine, days),
            )
            work = {w["agent"]: w for w in await cur.fetchall()}
            cur = await conn.execute(
                f"SELECT a.agent, {SHOWN_STATUS} AS status, a.decided_by IS NULL AS alone, count(*) AS n "  # noqa: S608
                f"FROM agents.actions a JOIN agents.runs r ON r.id = a.run_id WHERE {VISIBLE} "
                "AND a.created_at > now() - make_interval(days => %s) GROUP BY 1, 2, 3",
                (*mine, days),
            )
            actions = await cur.fetchall()
            cur = await conn.execute(
                "SELECT c->>'id' AS conversation, a.decided_at AS at FROM agents.actions a "  # noqa: S608
                "JOIN agents.runs r ON r.id = a.run_id, jsonb_array_elements(a.payload->'conversations') c "
                f"WHERE {VISIBLE} AND a.kind = 'drafts' AND a.decided_at > now() - make_interval(days => %s) "
                "AND a.status IN ('Done', 'Failed', 'Stopped')",  # one that broke off had asked for some
                (*mine, days),
            )
            asked = await cur.fetchall()
        hers, others = by_triage(outcomes["replies"], asked)
        return {
            "days": days, "currency": outcomes["currency"], "creditDays": outcomes["creditDays"], "few": FEW,
            "agents": [_agent(a, work.get(a), [x for x in actions if x["agent"] == a]) for a in AGENTS],
            "checkerCostUsd": round(work["checker"]["cost"], 6) if "checker" in work else 0,
            "replies": {"triage": replies(hers), "inbox": replies(others)},
        }


def _agent(name: str, work: dict | None, actions: list[dict]) -> dict:
    def having(*statuses: str, alone: bool | None = None) -> int:
        return sum(a["n"] for a in actions if a["status"] in statuses and alone in (None, a["alone"]))

    tasks = work["tasks"] if work else 0
    failed, held = (work["failed"], work["held_back"]) if work else (0, 0)
    approved, declined = having("Done", "Failed", "Stopped", "Unknown", "Working", alone=False), having("Declined")
    return {
        "agent": name, "tasks": tasks, "failed": failed, "heldBack": held,
        "alone": having("Done", alone=True), "approved": approved, "declined": declined,
        "unanswered": having("Expired"), "waiting": having("Waiting"),
        "approvedPercent": rate(approved, approved + declined), "costUsd": round(work["cost"], 6) if work else 0,
    }


def prompt_changes(limit: int = 20) -> list[dict]:
    """The log of prompt changes, newest first, as the page shows it."""

    def points(m: dict | None) -> int | None:
        return m["score"] if m else None

    return [
        {"date": e["date"], "prompt": e["prompt"], "what": e["what"], "model": e["model"],
         "before": points(e["before"]), "after": points(e["after"]), "accepted": e["accepted"]}
        for e in reversed(prompt_log.read()[-limit:])
    ]


@router.get("/scores")
async def scores(workspace: CurrentWorkspace, user: CurrentUser, request: Request, days: int = 30):
    found = await request.app.state.scores.read(
        workspace, user, request.state.correlation_id, 7 if days == 7 else 30)  # runs are kept for 30 days
    return found | {"prompts": prompt_changes()}
