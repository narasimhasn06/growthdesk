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
from psycopg.rows import dict_row
from psycopg_pool import AsyncConnectionPool, PoolTimeout

from .errors import Problem

log = logging.getLogger("agents.db")
MIGRATIONS = Path(__file__).parent / "migrations"
MIGRATION_LOCK = 250_024  # any fixed number: two copies starting together take turns


class Database:
    def __init__(self, conninfo: str):
        self._conninfo = conninfo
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
            log.warning("Database not reached: %s", type(e).__name__)
            raise Problem(503, "The knowledge base's database didn't answer. Try again in a minute.") from e

    async def _open(self) -> AsyncConnectionPool:
        if not self.configured:
            raise Problem(503, "The knowledge base isn't connected yet: set DATABASE_URL on the agents service.")
        async with self._opening:
            if self._pool is None:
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
                try:
                    async with pool.connection() as conn:
                        await migrate(conn)
                except BaseException:
                    await pool.close()  # the next request tries again
                    raise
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
