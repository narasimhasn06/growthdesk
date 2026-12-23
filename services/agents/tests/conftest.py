"""Shared test set-up. A pytest "fixture" is a function whose result is handed to any test that names it."""

import time

import httpx
import jwt
import pytest
from fastapi.testclient import TestClient

from app.config import Settings
from app.main import create_app

SIGNING_KEY = "test-only-signing-key-at-least-32-bytes-long!"
INTERNAL_KEY = "test-only-internal-key"


def token(role: str | list[str] = "Admin", **changes) -> str:
    """An access token like the gateway's TokenService makes."""
    now = int(time.time())
    claims = {
        "sub": "u1", "email": "ava@growthdesk.test", "role": role, "iat": now, "nbf": now, "exp": now + 900,
        "iss": "growthdesk", "aud": "growthdesk-api",
    }
    key = changes.pop("key", SIGNING_KEY)
    return jwt.encode(claims | changes, key, algorithm="HS256")


def headers(access_token: str | None = None, **more) -> dict[str, str]:
    return {"X-Internal-Key": INTERNAL_KEY, "Authorization": f"Bearer {access_token or token()}"} | more


class FakeOutside:
    """Stands in for the CRM and the AI providers, and keeps every request it was sent."""

    def __init__(self):
        self.requests: list[httpx.Request] = []
        self.workspace_role = "Manager"
        self.crm_status = 200
        self.ai_status = 200
        self.crm_down = False
        self.gemini_parts = [{"text": "secret thinking", "thought": True}, {"text": "They could sort enquiries."}]

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        if request.url.host == "crm.test":
            if self.crm_down:
                raise httpx.ConnectError("refused")
            if self.crm_status != 200 or request.url.path != "/api/crm/w/harbourline":
                return httpx.Response(self.crm_status if self.crm_status != 200 else 404)
            return httpx.Response(200, json={
                "slug": "harbourline", "name": "Harbourline Estates", "industry": "Property",
                "myRole": self.workspace_role, "canManage": self.workspace_role == "Manager",
            })
        if self.ai_status != 200:
            return httpx.Response(self.ai_status, text="provider detail that users must not see")
        if request.url.host == "api.anthropic.com":
            return httpx.Response(200, json={
                "content": [{"type": "text", "text": "They could book viewings."}],
                "usage": {"input_tokens": 1000, "output_tokens": 100},
            })
        return httpx.Response(200, json={
            "candidates": [{"content": {"parts": self.gemini_parts}}],
            "usageMetadata": {"promptTokenCount": 1000, "candidatesTokenCount": 60, "thoughtsTokenCount": 40},
        })


@pytest.fixture
def outside() -> FakeOutside:
    return FakeOutside()


@pytest.fixture
def make_client(outside, monkeypatch):
    # Settings must come from the test, never from the real keys of the machine it runs on
    for name in Settings.model_fields:
        monkeypatch.delenv(name.upper(), raising=False)

    def make(**changes) -> TestClient:
        values = {
            "jwt_signing_key": SIGNING_KEY, "internal_key": INTERNAL_KEY, "crm_base_url": "http://crm.test",
            "ai_provider": "Gemini", "gemini_api_key": "g-test",
        }
        http = httpx.AsyncClient(transport=httpx.MockTransport(outside))
        return TestClient(create_app(Settings(**(values | changes)), http), raise_server_exceptions=False)

    return make


@pytest.fixture
def client(make_client) -> TestClient:
    return make_client()
