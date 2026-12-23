"""The service's own tables (schema `agents`) in the Postgres that GrowthDesk already has.

No ORM here: the SQL is written out, with every value passed as a parameter. The schema changes are the numbered files
in `migrations/`, applied once each and in order, which is what EF Core's migrations do for the .NET services.

The connection is made on first use, not at start-up. So the service starts without a database (the Agents page still
works), and a sleeping Neon only delays the first request that needs it.
"""

import asyncio
import logging
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager
from pathlib import Path

import psycopg
from psycopg.conninfo import conninfo_to_dict
from psycopg.rows import dict_row
from psycopg_pool import AsyncConnectionPool, PoolTimeout

from .errors import Problem

log = logging.getLogger("agents.db")
MIGRATIONS = Path(__file__).parent / "migrations"
MIGRATION_LOCK = 250_024  # any fixed number: two copies starting together take turns


def why(e: Exception) -> str:
    """What to tell the page. The driver's own words go to the log only."""
    text = str(e)
    if "password" in text or ("role" in text and "does not exist" in text):
        return "The database refused the user name or password in DATABASE_URL."
    if "resolve" in text or "not known" in text or "No address" in text:
        return "The host name in DATABASE_URL wasn't found."
    if "database" in text and "does not exist" in text:
        return "The database named in DATABASE_URL doesn't exist."
    return "The knowledge base's database didn't answer. Try again in a minute."


class Database:
    def __init__(self, conninfo: str):
        self._conninfo = conninfo.strip()
        self._pool: AsyncConnectionPool | None = None
        self._opening = asyncio.Lock()

    @property
    def configured(self) -> bool:
        return bool(self._conninfo)

    @asynccontextmanager
    async def connection(self) -> AsyncIterator[psycopg.AsyncConnection]:
        """One connection and one transaction: it commits at the end, or rolls back if anything fails."""
        try:
            pool = self._pool or await self._open()
            async with pool.connection() as conn:
                yield conn
        except (psycopg.OperationalError, PoolTimeout) as e:
            log.warning("Database not reached: %s: %s", type(e).__name__, e)
            raise Problem(503, why(e)) from e

    async def _open(self) -> AsyncConnectionPool:
        if not self.configured:
            raise Problem(503, "The knowledge base isn't connected yet: set DATABASE_URL on the agents service.")
        try:
            conninfo_to_dict(self._conninfo)
        except psycopg.ProgrammingError:
            # `from None`: the driver's message repeats the string, password and all, so it must not reach the log
            raise Problem(
                503, "DATABASE_URL on the agents service can't be read. It must start with postgresql:// (no quotes)."
            ) from None
        async with self._opening:
            if self._pool is None:
                # The first connection is made without the pool, which would hide the reason and retry for a minute
                async with await psycopg.AsyncConnection.connect(
                    self._conninfo, row_factory=dict_row, prepare_threshold=None, connect_timeout=30
                ) as conn:
                    await migrate(conn)
                pool = AsyncConnectionPool(
                    self._conninfo,
                    open=False,
                    min_size=0,  # Neon can sleep when nobody is asking
                    max_size=4,
                    timeout=60,
                    check=AsyncConnectionPool.check_connection,  # Neon drops idle connections
                    kwargs={"row_factory": dict_row, "prepare_threshold": None},
                )
                await pool.open()
                self._pool = pool
        return self._pool

    async def close(self) -> None:
        if self._pool is not None:
            await self._pool.close()


async def migrate(conn: psycopg.AsyncConnection) -> None:
    await conn.execute("SELECT pg_advisory_xact_lock(%s)", (MIGRATION_LOCK,))
    await conn.execute("CREATE SCHEMA IF NOT EXISTS agents")
    await conn.execute(
        "CREATE TABLE IF NOT EXISTS agents.schema_migrations "
        "(name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())"
    )
    rows = await (await conn.execute("SELECT name FROM agents.schema_migrations")).fetchall()
    done = {r["name"] for r in rows}
    for file in sorted(MIGRATIONS.glob("*.sql")):
        if file.name not in done:
            await conn.execute(file.read_text(encoding="utf-8"))
            await conn.execute("INSERT INTO agents.schema_migrations (name) VALUES (%s)", (file.name,))
            log.info("Migration %s applied", file.name)
