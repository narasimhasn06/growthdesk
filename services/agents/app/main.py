"""The web app: start-up, the checks every request passes, and the endpoints. The Program.cs of this service.

Day 24: the service itself. The gateway lets a signed-in user through, this service checks the same token again, asks
the CRM whether the user belongs to the workspace, and can make one AI call. Day 25 adds the knowledge base
(documents.py), Day 26 the agent team (runs.py and team.py), Day 27 the second model that checks it (checker.py),
Day 28 what the agents may do and the switch that stops them (actions.py and control.py), Day 29 their scores
(scores.py) and the evaluation set of their prompts (evaluation/). Day 30: the MCP server for Claude (connector.py).
"""

import logging
import platform
import re
import uuid
from contextlib import asynccontextmanager

import httpx
from fastapi import FastAPI, Request
from fastapi.exceptions import RequestValidationError
from mcp.server.transport_security import TransportSecuritySettings
from starlette.exceptions import HTTPException

from .actions import Actions
from .actions import router as actions_router
from .auth import INTERNAL_HEADER, from_gateway
from .config import Settings
from .connector import PATH as MCP_PATH
from .connector import build as build_connector
from .control import Control
from .control import router as control_router
from .crm import CrmClient
from .db import Database
from .deps import CurrentUser, CurrentWorkspace, ManagedWorkspace
from .documents import router as documents_router
from .embeddings import Embeddings
from .errors import Problem, problem_response
from .knowledge import Knowledge
from .llm import Llm
from .runs import Runs
from .runs import router as runs_router
from .scores import Scores
from .scores import router as scores_router
from .team import Team

log = logging.getLogger("agents")
CORRELATION_HEADER = "X-Correlation-Id"


def create_app(settings: Settings | None = None, http: httpx.AsyncClient | None = None) -> FastAPI:
    """Builds the app. The tests pass their own settings and a fake HTTP client; uvicorn passes nothing."""
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s %(message)s")
    logging.getLogger("httpx").setLevel(logging.WARNING)  # it logs every address it calls
    settings = settings or Settings()
    http = http or httpx.AsyncClient()
    db = Database(settings.database_url.get_secret_value())

    @asynccontextmanager
    async def lifespan(_: FastAPI):
        async with connector.session_manager.run():
            yield
        await app.state.runs.close()  # before the database: a cut-off run still notes that it was
        await db.close()
        await http.aclose()

    # No /docs page: the service is only reached through the gateway
    app = FastAPI(title="GrowthDesk agents", lifespan=lifespan, openapi_url=None)
    app.state.settings = settings
    app.state.crm = crm = CrmClient(http, settings.crm_base_url)
    app.state.llm = llm = Llm(http, settings)
    app.state.knowledge = knowledge = Knowledge(db, Embeddings(http, settings, llm), llm)
    app.state.control = control = Control(db)
    app.state.actions = actions = Actions(db, crm, control)
    app.state.runs = Runs(db, Team(crm, knowledge, llm), control, actions)
    app.include_router(documents_router)
    app.include_router(runs_router)
    app.include_router(control_router)
    app.include_router(actions_router)
    app.state.scores = Scores(db, crm)
    app.include_router(scores_router)

    connector = build_connector(crm, settings)
    # Its one route goes into this app, so the gateway check below covers it too. Stateless: no session to lose
    app.router.routes.extend(connector.streamable_http_app(
        streamable_http_path=MCP_PATH, stateless_http=True, json_response=True,
        # That check is for servers a browser can reach by themselves; this one answers the gateway only
        transport_security=TransportSecuritySettings(enable_dns_rebinding_protection=False),
    ).routes)

    @app.middleware("http")
    async def gateway_only(request: Request, call_next):
        given = request.headers.get(CORRELATION_HEADER, "")
        ok = re.fullmatch(r"[A-Za-z0-9-]{1,64}", given)
        request.state.correlation_id = given if ok else uuid.uuid4().hex
        if request.url.path != "/health" and not from_gateway(request.headers.get(INTERNAL_HEADER), settings):
            response = problem_response(request, 401, "This service is reached through the GrowthDesk gateway only.")
        else:
            try:
                response = await call_next(request)
            except Exception:
                # The full error goes to the log under the correlation id; the caller never sees a stack trace
                log.exception("Unhandled error, correlation id %s", request.state.correlation_id)
                response = problem_response(request, 500, "Something went wrong in the agents service.")
        response.headers[CORRELATION_HEADER] = request.state.correlation_id
        return response

    @app.exception_handler(Problem)
    async def on_problem(request: Request, e: Problem):
        return problem_response(request, e.status, e.detail)

    @app.exception_handler(HTTPException)
    async def on_http_error(request: Request, e: HTTPException):
        return problem_response(request, e.status_code, str(e.detail))

    @app.exception_handler(RequestValidationError)
    async def on_invalid(request: Request, e: RequestValidationError):
        errors: dict[str, list[str]] = {}
        for item in e.errors():
            errors.setdefault(str(item["loc"][-1]), []).append(item["msg"])
        return problem_response(request, 400, "Please fix the items below.", errors=errors)

    # ---- Endpoints ----

    @app.get("/health")
    async def health():
        return {"status": "ok"}

    @app.get("/api/agents/ping")
    async def ping(user: CurrentUser):
        return {"service": "agents", "user": user.email or user.id, "roles": user.roles}

    @app.get("/api/agents/w/{ws}/status")
    async def status(workspace: CurrentWorkspace):
        return {
            "workspace": workspace.name,
            "myRole": workspace.my_role,
            "canAsk": workspace.can_edit,
            "canManage": workspace.can_manage,
            "knowledge": db.configured,
            "python": platform.python_version(),
            "ai": {
                "on": bool(llm.provider), "provider": llm.provider, "model": llm.model, "checker": llm.checker_model,
            },
        }

    @app.post("/api/agents/w/{ws}/test")
    async def test_ai(workspace: ManagedWorkspace):
        """One small AI call with a fixed question, to prove the whole path. No customer data is sent."""
        answer = await llm.ask(
            "You help a small business. Answer in one plain sentence of at most 30 words. No links, no lists.",
            f"What could a team of AI agents take off the hands of {workspace.name} ({workspace.industry})?",
        )
        return {
            "text": answer.text,
            "inputTokens": answer.input_tokens,
            "outputTokens": answer.output_tokens,
            "costUsd": answer.cost_usd,
            "ms": answer.ms,
        }

    return app
