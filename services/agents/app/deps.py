"""What endpoints can ask for: the signed-in user and the workspace they are in.

FastAPI runs these before an endpoint and passes in the result, like .NET's injected services. An endpoint that takes a
`CurrentWorkspace` can't run for a workspace the user isn't in; one that takes a `ManagedWorkspace` needs a manager.
"""

import re
from typing import Annotated

from fastapi import Depends, Request

from .auth import User, read_user
from .crm import Workspace
from .errors import Problem

SLUG = re.compile(r"[a-z0-9-]{1,60}")


def current_user(request: Request) -> User:
    user = read_user(request.headers.get("Authorization"), request.app.state.settings)
    if user.connected_to:  # Day 30: Claude has its own way in (connector.py), and only the tools there
        raise Problem(403, "This connection may use the MCP server only.")
    return user


CurrentUser = Annotated[User, Depends(current_user)]


async def current_workspace(ws: str, request: Request, user: CurrentUser) -> Workspace:
    slug = ws.lower()
    if not SLUG.fullmatch(slug):  # also keeps odd characters out of the CRM address
        raise Problem(404, "Workspace not found.")
    return await request.app.state.crm.workspace(slug, user, request.state.correlation_id)


CurrentWorkspace = Annotated[Workspace, Depends(current_workspace)]


async def managed_workspace(workspace: CurrentWorkspace) -> Workspace:
    if not workspace.can_manage:
        raise Problem(403, "Only a workspace manager can do this.")
    return workspace


ManagedWorkspace = Annotated[Workspace, Depends(managed_workspace)]
