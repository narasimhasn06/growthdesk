"""Who is calling. Two locks, checked in this order:

1. X-Internal-Key: only the GrowthDesk gateway knows it, so nobody can call this service around the gateway.
2. The user's own access token (JWT), the same one the .NET services check: signature, issuer, audience, expiry.
"""

import hmac
from dataclasses import dataclass

import jwt

from .config import Settings
from .errors import Problem

INTERNAL_HEADER = "X-Internal-Key"
KNOWN_ROLES = {"Admin", "Agent", "Viewer"}


@dataclass(frozen=True)
class User:
    id: str
    email: str
    roles: tuple[str, ...]
    token: str  # passed on to the CRM, which applies its own rules to the same user
    connected_to: str = ""  # Day 30: the one workspace of a token that the gateway made for Claude


def from_gateway(given: str | None, settings: Settings) -> bool:
    # compare_digest takes the same time however much of the key is right, so timing gives nothing away
    return hmac.compare_digest((given or "").encode(), settings.internal_key.get_secret_value().encode())


def read_user(authorization: str | None, settings: Settings) -> User:
    scheme, _, token = (authorization or "").partition(" ")
    if scheme.lower() != "bearer" or not token:
        raise Problem(401, "Sign in first.")
    try:
        claims = jwt.decode(
            token,
            settings.jwt_signing_key.get_secret_value(),
            algorithms=["HS256"],  # fixed here, never taken from the token
            issuer=settings.jwt_issuer,
            audience=settings.jwt_audience,
            leeway=30,
            options={"require": ["exp", "sub"]},
        )
    except jwt.InvalidTokenError as e:
        raise Problem(401, "Your sign-in has expired or isn't valid.") from e
    # .NET writes one role as a string and several as a list
    role = claims.get("role", [])
    roles = tuple(r for r in ([role] if isinstance(role, str) else role) if r in KNOWN_ROLES)
    if not roles:
        raise Problem(403, "Your account has no GrowthDesk role.")
    return User(claims["sub"], claims.get("email", ""), roles, token, claims.get("mcp_ws", ""))
