"""Day 28: how far each agent may go, and the switch that stops them all.

Both are settings of a workspace. A level says what happens when an agent wants to do something: it does it ("alone"),
it waits for a person's yes ("ask", unless a manager chose otherwise), or it doesn't ("never"). Reading is always
allowed; only the switch stops that too.
"""

import logging
from dataclasses import dataclass
from datetime import datetime
from typing import Literal

import psycopg
from fastapi import APIRouter, Request
from psycopg.types.json import Jsonb
from pydantic import BaseModel

from .auth import User
from .crm import Workspace
from .db import Database
from .deps import CurrentUser, CurrentWorkspace, ManagedWorkspace
from .errors import Problem

log = logging.getLogger("agents.control")
router = APIRouter(prefix="/api/agents/w/{ws}/control")

Level = Literal["alone", "ask", "never"]
AGENTS = {  # who can act, and what it can do
    "triage": "Ask the inbox AI to write suggested replies for customers who have none. They wait for approval.",
    "research": "Tell the team when the documents don't answer a question.",
    "reporting": "Send its report to the team by Telegram, Slack and email.",
}
WORDS = {"alone": "acts alone", "ask": "asks first", "never": "only reads"}
STOPPED = "The agents are stopped in this workspace. A manager can start them again."


class Stopped(Exception):
    """Someone used the switch. Not a Problem: the agents carry on after those, and may not after this."""


@dataclass(frozen=True)
class State:
    stopped: bool
    stopped_by: str | None
    stopped_at: datetime | None
    levels: dict[str, Level]


def name_of(user: User) -> str:
    return user.email or user.id


class Control:
    def __init__(self, db: Database):
        self._db = db

    async def state(self, slug: str, conn: psycopg.AsyncConnection | None = None) -> State:
        if conn is None:
            async with self._db.connection() as own:
                return await self.state(slug, own)
        cur = await conn.execute("SELECT * FROM agents.controls WHERE workspace = %s", (slug,))
        row = await cur.fetchone() or {"stopped": False, "stopped_by": None, "stopped_at": None, "levels": {}}
        # A level this version doesn't know counts as the careful one
        levels = {a: row["levels"].get(a) if row["levels"].get(a) in WORDS else "ask" for a in AGENTS}
        return State(row["stopped"], row["stopped_by"], row["stopped_at"], levels)

    async def stopped(self, slug: str, conn: psycopg.AsyncConnection | None = None) -> bool:
        return (await self.state(slug, conn)).stopped

    async def history(self, slug: str) -> list[dict]:
        async with self._db.connection() as conn:
            cur = await conn.execute(
                "SELECT at, who, what FROM agents.control_log WHERE workspace = %s ORDER BY id DESC LIMIT 10", (slug,)
            )
            return await cur.fetchall()

    async def set_level(self, slug: str, agent: str, level: Level, user: User) -> None:
        async with self._db.connection() as conn:
            await conn.execute(
                "INSERT INTO agents.controls (workspace, levels) VALUES (%s, %s) "
                "ON CONFLICT (workspace) DO UPDATE SET levels = agents.controls.levels || excluded.levels",
                (slug, Jsonb({agent: level})),
            )
            await self._note(conn, slug, name_of(user), f"{agent.capitalize()} {WORDS[level]}")

    async def switch(self, slug: str, stop: bool, user: User) -> bool:
        """False when it already stood that way."""
        async with self._db.connection() as conn:
            cur = await conn.execute(
                "INSERT INTO agents.controls AS c (workspace, stopped, stopped_by, stopped_at) "
                "VALUES (%(ws)s, %(stop)s, %(who)s, now()) ON CONFLICT (workspace) DO UPDATE "
                "SET stopped = %(stop)s, stopped_by = %(who)s, stopped_at = now() WHERE c.stopped <> %(stop)s "
                "RETURNING 1",
                {"ws": slug, "stop": stop, "who": name_of(user)},
            )
            changed = await cur.fetchone() is not None
            if changed:
                await self._note(conn, slug, name_of(user), "Stopped the agents" if stop else "Started the agents")
            return changed

    async def note(self, slug: str, who: str, what: str) -> None:
        async with self._db.connection() as conn:
            await self._note(conn, slug, who, what)

    async def _note(self, conn: psycopg.AsyncConnection, slug: str, who: str, what: str) -> None:
        await conn.execute(
            "INSERT INTO agents.control_log (workspace, who, what) VALUES (%s, %s, %s)", (slug, who, what[:300])
        )


# ---- endpoints ----


class NewLevel(BaseModel):
    level: Level


async def _view(control: Control, workspace: Workspace) -> dict:
    state = await control.state(workspace.slug)
    return {
        "stopped": state.stopped,
        "stoppedBy": state.stopped_by if state.stopped else None,
        "stoppedAt": state.stopped_at if state.stopped else None,
        "canStop": workspace.can_edit,
        "canManage": workspace.can_manage,
        "agents": [{"agent": a, "can": AGENTS[a], "level": state.levels[a]} for a in AGENTS],
        "history": await control.history(workspace.slug),
    }


@router.get("")
async def read(workspace: CurrentWorkspace, request: Request):
    return await _view(request.app.state.control, workspace)


@router.put("/levels/{agent}")
async def set_level(agent: str, body: NewLevel, workspace: ManagedWorkspace, user: CurrentUser, request: Request):
    if agent not in AGENTS:
        raise Problem(404, "There is no agent of this name that can act.")
    control = request.app.state.control
    await control.set_level(workspace.slug, agent, body.level, user)
    return await _view(control, workspace)


@router.post("/stop")
async def stop(workspace: CurrentWorkspace, user: CurrentUser, request: Request):
    # Stopping can't do harm, so a seat may do it too. Starting again is a manager's decision.
    if not workspace.can_edit:
        raise Problem(403, "Your role in this workspace is read-only, so you can't stop the agents.")
    await request.app.state.runs.stop(workspace, user, request.state.correlation_id)
    return await _view(request.app.state.control, workspace)


@router.post("/start")
async def start(workspace: ManagedWorkspace, user: CurrentUser, request: Request):
    await request.app.state.runs.start_again(workspace, user, request.state.correlation_id)
    return await _view(request.app.state.control, workspace)
