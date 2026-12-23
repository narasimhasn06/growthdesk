"""The web app: start-up, the checks every request passes, and the endpoints. The Program.cs of this service.

Day 24: the service itself. The gateway lets a signed-in user through, this service checks the same token again, asks
the CRM whether the user belongs to the workspace, and can make one AI call. Later days add the knowledge base (25)
and the agent team (26 on).
"""

import logging
import platform
import re
import uuid
from contextlib import asynccontextmanager
from typing import Annotated

import httpx
from fastapi import Depends, FastAPI, Request
from fastapi.exceptions import RequestValidationError
from starlette.exceptions import HTTPException

from .auth import INTERNAL_HEADER, User, from_gateway, read_user
from .config import Settings
from .crm import CrmClient, Workspace
from .errors import Problem, problem_response
from .llm import Llm

log = logging.getLogger("agents")
CORRELATION_HEADER = "X-Correlation-Id"
SLUG = re.compile(r"[a-z0-9-]{1,60}")


# ---- Dependencies: FastAPI runs these before an endpoint and passes in the result, like .NET's injected services ----


def current_user(request: Request) -> User:
    return read_user(request.headers.get("Authorization"), request.app.state.settings)


CurrentUser = Annotated[User, Depends(current_user)]


async def current_workspace(ws: str, request: Request, user: CurrentUser) -> Workspace:
    """Every /w/{ws}/ endpoint asks for this, so none can run for a workspace the user isn't in."""
    slug = ws.lower()
    if not SLUG.fullmatch(slug):  # also keeps odd characters out of the CRM address
        raise Problem(404, "Workspace not found.")
    return await request.app.state.crm.workspace(slug, user, request.state.correlation_id)


CurrentWorkspace = Annotated[Workspace, Depends(current_workspace)]


def create_app(settings: Settings | None = None, http: httpx.AsyncClient | None = None) -> FastAPI:
    """Builds the app. The tests pass their own settings and a fake HTTP client; uvicorn passes nothing."""
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s %(message)s")
    logging.getLogger("httpx").setLevel(logging.WARNING)  # it logs every address it calls
    settings = settings or Settings()
    http = http or httpx.AsyncClient()

    @asynccontextmanager
    async def lifespan(_: FastAPI):
        yield
        await http.aclose()

    # No /docs page: the service is only reached through the gateway
    app = FastAPI(title="GrowthDesk agents", lifespan=lifespan, openapi_url=None)
    app.state.settings = settings
    app.state.crm = CrmClient(http, settings.crm_base_url)
    app.state.llm = Llm(http, settings)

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
        llm: Llm = app.state.llm
        return {
            "workspace": workspace.name,
            "myRole": workspace.my_role,
            "canManage": workspace.can_manage,
            "python": platform.python_version(),
            "ai": {"on": bool(llm.provider), "provider": llm.provider, "model": llm.model},
        }

    @app.post("/api/agents/w/{ws}/test")
    async def test_ai(workspace: CurrentWorkspace):
        """One small AI call with a fixed question, to prove the whole path. No customer data is sent."""
        if not workspace.can_manage:
            raise Problem(403, "Only a workspace manager can run the AI test.")
        answer = await app.state.llm.ask(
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
