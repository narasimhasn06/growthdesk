"""The one way this service reaches GrowthDesk's data: the CRM's own API, as the signed-in user.

The agents never read the CRM's tables. The CRM answers 404 for a workspace the user isn't a member of, so its
membership and seat rules hold here too, without being written a second time in Python.
"""

import logging
import re
from dataclasses import dataclass

import httpx

from .auth import User
from .errors import Problem

log = logging.getLogger("agents.crm")

# Day 28: the only two things the agents can make the CRM do. Neither writes to a customer: the first puts a suggested
# reply in the approval queue, the second tells the team something.
WRITES = re.compile(r"/inbox/conversations/[0-9a-f-]{36}/analyze|/agents/notice")

# Day 30: what Claude can make the CRM do through the MCP server. Nothing here sends; the CRM has the same list.
CONNECTOR_WRITES = re.compile(r"/contacts/[0-9a-f-]{36}/(notes|drafts)|/leads/[0-9a-f-]{36}/move")


@dataclass(frozen=True)
class Workspace:
    slug: str
    name: str
    industry: str
    my_role: str  # Manager, Seat or Viewer
    can_edit: bool
    can_manage: bool


class CrmClient:
    def __init__(self, http: httpx.AsyncClient, base_url: str):
        self._http = http
        self._base = base_url.rstrip("/")

    async def workspace(self, slug: str, user: User, correlation_id: str) -> Workspace:
        w = await self.get(slug, "", user, correlation_id)
        return Workspace(w["slug"], w["name"], w["industry"], w["myRole"], w["canEdit"], w["canManage"])

    async def get(self, slug: str, path: str, user: User, correlation_id: str, **query: str | int) -> dict:
        """Reads from the workspace's part of the CRM API."""
        return await self._send("GET", slug, path, user, correlation_id, params=query or None)

    async def post(self, slug: str, path: str, user: User, correlation_id: str, body: dict | None = None) -> dict:
        """One of the WRITES above. Anything else is a mistake in this service, so it stops here."""
        if not WRITES.fullmatch(path):
            raise ValueError(f"The agents may not write to {path}")
        return await self._send("POST", slug, path, user, correlation_id, json=body)

    async def connector(self, user: User, path: str, correlation_id: str, body: dict | None = None, **query: str | int):
        """Day 30: a call for Claude, in the workspace it was connected to. A body makes it a write. The CRM's own words
        about what is wrong come back, because Claude can act on them."""
        if body is None:
            return await self._send(
                "GET", user.connected_to, path, user, correlation_id, explain=True, params=query or None
            )
        if not CONNECTOR_WRITES.fullmatch(path):
            raise ValueError(f"Claude may not write to {path}")
        return await self._send("POST", user.connected_to, path, user, correlation_id, explain=True, json=body)

    async def _send(
        self, method: str, slug: str, path: str, user: User, correlation_id: str, explain: bool = False, **request
    ) -> dict:
        headers = {"Authorization": f"Bearer {user.token}", "X-Correlation-Id": correlation_id}
        url = f"{self._base}/api/crm/w/{slug}{path}"
        try:
            res = await self._http.request(method, url, headers=headers, timeout=20, **request)
        except httpx.HTTPError as e:
            log.warning("CRM not reached: %s", type(e).__name__)
            raise Problem(502, "The CRM service didn't answer. Try again in a minute.") from e
        if explain and res.status_code in (400, 403, 404, 409):
            raise Problem(res.status_code, reason(res))
        if res.status_code == 404:
            raise Problem(404, "Workspace not found." if method == "GET" else "The CRM service didn't find this.")
        if res.status_code in (401, 403):
            raise Problem(res.status_code, "The CRM service refused this sign-in.")
        if res.status_code != 200:
            log.warning("CRM answered %s", res.status_code)
            raise Problem(502, f"The CRM service answered {res.status_code}.")
        return res.json()


def reason(res: httpx.Response) -> str:
    """The message of a ProblemDetails answer, with the fields it is about."""
    try:
        body = res.json()
        fields = [text for texts in (body.get("errors") or {}).values() for text in texts]
        return " ".join(fields) or body.get("detail") or f"The CRM service answered {res.status_code}."
    except (ValueError, AttributeError):
        return f"The CRM service answered {res.status_code}."
