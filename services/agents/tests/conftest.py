"""Shared test set-up. A pytest "fixture" is a function whose result is handed to any test that names it."""

import json
import os
import time

import httpx
import jwt
import psycopg
import pytest
from fastapi.testclient import TestClient

from app import llm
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


def pretend_embedding(text: str) -> list[float]:
    """Close together when two texts touch the same subject, whatever words they use."""
    subjects = [("sale fee", "charge", "sell my"), ("deposit",), ("pets", "dog", "cat"), ("viewing", "look round")]
    values = [0.01] + [float(any(w in text.lower() for w in words)) for words in subjects]
    return values + [0.0] * (768 - len(values))


class FakeOutside:
    """Stands in for the CRM and the AI providers, and keeps every request it was sent."""

    def __init__(self):
        self.requests: list[httpx.Request] = []
        self.workspace_role = "Manager"
        self.crm_status = 200
        self.ai_status = 200
        self.busy = 0  # how many of the next AI calls answer 503
        self.crm_down = False
        self.workspaces = {"harbourline": "Harbourline Estates"}
        self.embeddings_status = 200
        self.gemini_parts = [{"text": "secret thinking", "thought": True}, {"text": "They could sort enquiries."}]

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        if request.url.host == "crm.test":
            if self.crm_down:
                raise httpx.ConnectError("refused")
            slug = request.url.path.removeprefix("/api/crm/w/")
            if self.crm_status != 200 or slug not in self.workspaces:
                return httpx.Response(self.crm_status if self.crm_status != 200 else 404)
            return httpx.Response(200, json={
                "slug": slug, "name": self.workspaces[slug], "industry": "Property",
                "myRole": self.workspace_role, "canEdit": self.workspace_role != "Viewer",
                "canManage": self.workspace_role == "Manager",
            })
        if self.busy:
            self.busy -= 1
            return httpx.Response(503)
        if request.url.path.endswith(":batchEmbedContents"):
            if self.embeddings_status != 200:
                return httpx.Response(self.embeddings_status)
            texts = [r["content"]["parts"][0]["text"] for r in json.loads(request.content)["requests"]]
            return httpx.Response(200, json={"embeddings": [{"values": pretend_embedding(t)} for t in texts]})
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
    monkeypatch.setattr(llm, "WAITS", (0, 0))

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


@pytest.fixture
def database() -> str:
    """An empty knowledge base in a real Postgres with pgvector. Without AGENTS_TEST_DB these tests are skipped."""
    conninfo = os.environ.get("AGENTS_TEST_DB")
    if not conninfo:
        pytest.skip("AGENTS_TEST_DB is not set")
    with psycopg.connect(conninfo, autocommit=True) as conn:
        name = conn.info.dbname
        if not name.endswith("_test"):
            pytest.fail(f"AGENTS_TEST_DB is {name!r}. These tests empty the tables: the name must end in _test.")
        conn.execute("DROP SCHEMA IF EXISTS agents CASCADE")
    return conninfo


@pytest.fixture
def kb(make_client, database):
    """A client whose knowledge base works. `with` keeps one event loop for the whole test, as the pool needs."""
    with make_client(database_url=database) as client:
        yield client
