"""Day 26's endpoints and the log behind them: give the team a task, follow it, read what every agent did.
Day 28: a run ends early when someone uses the stop switch, and the team is told when something fails.

A task takes longer than a web request should, so POST answers at once with the run's id and the work goes on in the
background; the page asks for the run every two seconds until it is finished.
"""

import asyncio
import logging
from typing import Annotated
from uuid import UUID

from fastapi import APIRouter, Request
from psycopg.types.json import Jsonb
from pydantic import BaseModel, StringConstraints

from .actions import Actions
from .auth import User
from .control import STOPPED, Control, Stopped, name_of
from .crm import Workspace
from .db import Database
from .deps import CurrentUser, CurrentWorkspace
from .errors import Problem
from .team import Job, Team

log = logging.getLogger("agents.runs")
router = APIRouter(prefix="/api/agents/w/{ws}")

TIME_LIMIT = 240  # seconds for a whole run
KEEP_DAYS = 30
INTERNAL = {"forAi", "check", "drafts"}  # what the agents tell each other; never stored or shown
# A run still "Running" after ten minutes was cut off, for example by a restart: nothing is left that could finish it
STATUS = (
    "CASE WHEN r.status = 'Running' AND r.started_at < now() - interval '10 minutes' "
    "THEN 'Interrupted' ELSE r.status END"
)
# A seat sees only its own customers in the CRM, so it may not read a run that someone else's wider view went into
VISIBLE = "r.workspace = %s AND (%s OR r.started_by = %s)"


class Runs:
    def __init__(self, db: Database, team: Team, control: Control, actions: Actions):
        self._db = db
        self._team = team
        self._control = control
        self._actions = actions
        self._tasks: dict[asyncio.Task, str] = {}  # with the workspace each works for, "" for a message to the team
        self._switched_off: set[asyncio.Task] = set()  # cancelled by the switch, not by a restart

    async def start(self, workspace: Workspace, user: User, task: str, correlation_id: str) -> UUID:
        async with self._db.connection() as conn:
            await conn.execute("SELECT pg_advisory_xact_lock(hashtext(%s))", (f"run {workspace.slug}",))
            await conn.execute(
                "DELETE FROM agents.runs WHERE workspace = %s AND started_at < now() - make_interval(days => %s)",
                (workspace.slug, KEEP_DAYS),
            )
            if await self._control.stopped(workspace.slug, conn):
                raise Problem(409, STOPPED)
            cur = await conn.execute(
                f"SELECT 1 FROM agents.runs r WHERE r.workspace = %s AND {STATUS} = 'Running'",  # noqa: S608
                (workspace.slug,),
            )
            if await cur.fetchone():
                raise Problem(409, "The team is already working on a task here. Wait until it has finished.")
            cur = await conn.execute(
                "INSERT INTO agents.runs (workspace, task, started_by, started_by_name) VALUES (%s, %s, %s, %s) "
                "RETURNING id",
                (workspace.slug, task, user.id, name_of(user)),
            )
            run_id = (await cur.fetchone())["id"]
        self._in_background(self._work(run_id, workspace, user, task, correlation_id), workspace.slug)
        return run_id

    def _in_background(self, work, slug: str = "") -> None:
        task = asyncio.create_task(work)
        self._tasks[task] = slug  # asyncio itself keeps only a weak reference

        def ended(t: asyncio.Task) -> None:
            self._tasks.pop(t, None)
            self._switched_off.discard(t)

        task.add_done_callback(ended)

    # ---- the switch ----

    async def stop(self, workspace: Workspace, user: User, correlation_id: str) -> None:
        try:
            changed = await self._control.switch(workspace.slug, True, user)
        finally:  # what works here ends even if the database can't be reached
            for task, slug in list(self._tasks.items()):
                if slug == workspace.slug:
                    self._switched_off.add(task)
                    task.cancel()
        if changed:
            self._in_background(self._tell_switched(workspace, user, correlation_id, "stopped"))

    async def start_again(self, workspace: Workspace, user: User, correlation_id: str) -> None:
        if await self._control.switch(workspace.slug, False, user):
            self._in_background(self._tell_switched(workspace, user, correlation_id, "started again"))

    async def _tell_switched(self, workspace: Workspace, user: User, correlation_id: str, what: str) -> None:
        text = f"The AI agents were {what} by {name_of(user)}."
        ok, result = await self._actions.tell(
            workspace, user, correlation_id, text, f"AI agents {what}", text, even_stopped=True)
        await self._control.note(workspace.slug, "GrowthDesk", f"{'Team told' if ok else 'Team not told'}. {result}")

    # ---- a run ----

    async def _log(self, run_id: UUID, agent, action, detail, input_tokens=0, output_tokens=0, cost_usd=0.0, ms=0
                   ) -> None:
        detail = detail.replace("\x00", "")[:1000]
        async with self._db.connection() as conn:
            await conn.execute(
                "INSERT INTO agents.run_steps "
                "(run_id, agent, action, detail, input_tokens, output_tokens, cost_usd, ms) "
                "VALUES (%s, %s, %s, %s, %s, %s, %s, %s)",
                (run_id, agent, action, detail, input_tokens, output_tokens, cost_usd, ms),
            )

    async def _work(self, run_id: UUID, workspace: Workspace, user: User, task: str, correlation_id: str) -> None:
        async def log_step(*step, **used) -> None:
            await self._log(run_id, *step, **used)
            # Also here, because the switch may have been used in another copy of this service
            if await self._control.stopped(workspace.slug):
                raise Stopped

        wrong: list[str] = []  # what the team is told
        try:
            async with asyncio.timeout(TIME_LIMIT):
                out = await self._team.work(task, Job(workspace, user, correlation_id, log_step))
                wrong = [f"{r['agent'].capitalize()}: {r['note']}" for r in out["results"] if r["failed"]]
                try:
                    wrong += await self._actions.handle(run_id, workspace, user, correlation_id, out, log_step)
                except (Stopped, TimeoutError):
                    raise
                except Exception:  # the answer is there: a fault while acting on it mustn't cost the user that
                    log.exception("Run %s couldn't act, correlation id %s", run_id, correlation_id)
                    wrong.append("Something went wrong while acting on the results.")
            status = "Done" if any(not r["failed"] for r in out["results"]) else "Failed"
            await self._finish(run_id, status, out["answer"], out["note"], out["results"], out["checked"])
        except Stopped:
            await self._switched(run_id, workspace)
            return
        except asyncio.CancelledError:
            if asyncio.current_task() in self._switched_off:
                await self._switched(run_id, workspace)
                return
            # the service is stopping
            await self._finish(run_id, "Interrupted", None, "The service restarted before the team was done.", [])
            raise
        except TimeoutError:
            wrong = [f"The team took longer than {TIME_LIMIT // 60} minutes."]
            await self._finish(run_id, "Failed", None, wrong[0], [])
        except Exception:
            log.exception("Run %s failed, correlation id %s", run_id, correlation_id)
            wrong = ["Something went wrong in the agents service."]
            try:
                await self._finish(run_id, "Failed", None, wrong[0], [])
            except Problem:
                log.warning("Run %s could not be closed", run_id)  # it shows as Interrupted after ten minutes
        if wrong:
            await self._alert(run_id, workspace, user, correlation_id, wrong)

    async def _switched(self, run_id: UUID, workspace: Workspace) -> None:
        by = (await self._control.state(workspace.slug)).stopped_by or "someone"
        async with self._db.connection() as conn:
            await conn.execute(
                "UPDATE agents.actions SET status = 'Stopped', result = 'Stopped while it was being done: it may have "
                "happened in part.' WHERE run_id = %s AND status = 'Working'",
                (run_id,),
            )
        await self._log(run_id, "manager", "Stopped", f"The agents were stopped by {by}.")
        await self._finish(run_id, "Stopped", None, f"The agents were stopped by {by} before the team was done.", [])

    async def _alert(self, run_id: UUID, workspace: Workspace, user: User, correlation_id: str, wrong: list[str]
                     ) -> None:
        """Failures reach the team's phones, not only the page. The task isn't in it: a user may have typed a name."""
        text = f"An agent task failed, in full or in part. {' '.join(dict.fromkeys(wrong))}"[:500]
        try:
            ok, result = await self._actions.tell(
                workspace, user, correlation_id, text, "AI agent task failed", text, even_stopped=True)
            what = f"Team told about the failure. {result}" if ok else f"The team could not be told: {result}"
            await self._log(run_id, "manager", "Alert" if ok else "Failed", what)
        except Exception:
            log.exception("Run %s: the alert failed", run_id)

    async def _finish(
        self, run_id: UUID, status: str, answer: str | None, note: str | None, results: list[dict],
        checked: str | None = None,
    ) -> None:
        shown = [{k: v for k, v in r.items() if k not in INTERNAL} for r in results]
        async with self._db.connection() as conn:
            await conn.execute(
                "UPDATE agents.runs SET status = %s, answer = %s, note = %s, results = %s, "
                "checked = %s, finished_at = now() WHERE id = %s",
                (status, answer, note, Jsonb(shown), checked, run_id),
            )

    async def close(self) -> None:
        for task in list(self._tasks):
            task.cancel()
        await asyncio.gather(*self._tasks, return_exceptions=True)

    async def latest(self, workspace: Workspace, user: User) -> list[dict]:
        async with self._db.connection() as conn:
            cur = await conn.execute(
                f"SELECT r.id, r.task, {STATUS} AS status, r.started_by_name, r.started_at, "  # noqa: S608
                "       coalesce(sum(s.cost_usd), 0)::float8 AS cost, count(s.id) AS steps, "
                "       (SELECT count(*) FROM agents.actions a WHERE a.run_id = r.id AND a.status = 'Waiting' "
                "        AND a.created_at > now() - interval '24 hours') AS waiting "
                f"FROM agents.runs r LEFT JOIN agents.run_steps s ON s.run_id = r.id WHERE {VISIBLE} "
                "GROUP BY r.id ORDER BY r.started_at DESC LIMIT 20",
                (workspace.slug, workspace.my_role != "Seat", user.id),
            )
            return await cur.fetchall()

    async def get(self, workspace: Workspace, user: User, run_id: UUID) -> tuple[dict, list[dict]]:
        async with self._db.connection() as conn:
            cur = await conn.execute(
                f"SELECT r.*, {STATUS} AS shown_status FROM agents.runs r WHERE {VISIBLE} AND r.id = %s",  # noqa: S608
                (workspace.slug, workspace.my_role != "Seat", user.id, run_id),
            )
            run = await cur.fetchone()
            if run is None:
                raise Problem(404, "Run not found.")
            cur = await conn.execute(
                "SELECT at, agent, action, detail, input_tokens, output_tokens, cost_usd::float8 AS cost, ms "
                "FROM agents.run_steps WHERE run_id = %s ORDER BY id",
                (run_id,),
            )
            return run, await cur.fetchall()


class NewRun(BaseModel):
    task: Annotated[str, StringConstraints(strip_whitespace=True, min_length=5, max_length=500, pattern=r"^[^\x00]*$")]


def _runs(request: Request) -> Runs:
    return request.app.state.runs


@router.post("/runs", status_code=202)
async def start(body: NewRun, workspace: CurrentWorkspace, user: CurrentUser, request: Request):
    if not workspace.can_edit:
        raise Problem(403, "Your role in this workspace is read-only, so you can't give the team a task.")
    return {"id": await _runs(request).start(workspace, user, body.task, request.state.correlation_id)}


@router.get("/runs")
async def latest(workspace: CurrentWorkspace, user: CurrentUser, request: Request):
    return [
        {"id": r["id"], "task": r["task"], "status": r["status"], "startedBy": r["started_by_name"],
         "startedAt": r["started_at"], "steps": r["steps"], "costUsd": r["cost"], "waiting": r["waiting"]}
        for r in await _runs(request).latest(workspace, user)
    ]


@router.get("/runs/{run_id}")
async def one(run_id: UUID, workspace: CurrentWorkspace, user: CurrentUser, request: Request):
    run, steps = await _runs(request).get(workspace, user, run_id)
    return {
        "id": run["id"], "task": run["task"], "status": run["shown_status"], "startedBy": run["started_by_name"],
        "startedAt": run["started_at"], "finishedAt": run["finished_at"], "answer": run["answer"], "note": run["note"],
        "checked": run["checked"], "actions": await request.app.state.actions.of(run_id),
        "results": run["results"], "costUsd": round(sum(s["cost"] for s in steps), 6),
        "steps": [
            {"at": s["at"], "agent": s["agent"], "action": s["action"], "detail": s["detail"],
             "inputTokens": s["input_tokens"], "outputTokens": s["output_tokens"], "costUsd": s["cost"], "ms": s["ms"]}
            for s in steps
        ],
    }
