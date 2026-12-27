"""Shared test set-up. A pytest "fixture" is a function whose result is handed to any test that names it."""

import json
import os
import time
import uuid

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


def conversation(name: str, last_message_at, **changes) -> dict:
    """A row of the CRM's inbox list (ConversationRow), with the fields the triage agent reads."""
    return {
        "id": str(uuid.uuid5(uuid.NAMESPACE_DNS, name)), "contactName": name,
        "status": "Open", "lastChannel": "Email", "lastDirection": "In",
        "lastPreview": "Is it still free?", "lastMessageAt": last_message_at.isoformat(), "optedOut": False,
        "temperature": None, "urgency": "Normal", "aiUrgency": None, "aiCategory": None, "aiMood": None,
        "needsHuman": False, "humanReason": None, "hasDraft": False,
    } | changes


def dashboard(days: int) -> dict:
    return {
        "days": days, "currency": "GBP",
        "leads": {"new": 12, "bySource": [{"label": "Website", "count": 8}, {"label": "Facebook", "count": 4}],
                  "hot": 2, "warm": 5, "cool": 9},
        "outcomes": {"won": 3, "wonValue": 12500.0, "lost": 1, "winRate": 75},
        "speed": {"leads": 12, "measured": 10, "medianSeconds": 240.0, "within5Min": 6, "automatic": 4},
        "inbox": {"open": 7, "unread": 3, "needsHuman": 1, "pendingDrafts": 2, "inbound": 40, "outbound": 38},
        "calls": {"missed": 2, "textedBack": 2, "answered": 5},
        "bookings": {"upcoming": 4, "made": 6, "byVoice": 1, "cancelled": 1},
        "waiting": [{"contactName": "Secret Name"}],
    }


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
        self.conversations: list[dict] = []
        self.reads_status = 200  # of the inbox and the dashboard
        self.inbox_ai = {"enabled": True, "suggestReplies": True}
        self.queued = 1  # what the CRM answers when it is asked for a suggested reply
        self.write_status = 200
        self.told = {"telegram": "Sent", "slack": "Off", "email": "Off"}  # where a message to the team went
        self.outcomes: list[dict] = []  # Day 29: what became of the suggested replies
        self.on_write = None  # called at each POST to the CRM
        self.replies: list[str] = []  # what Gemini says next, one for each call; then gemini_parts again
        self.check_status = 200  # of the checker's model, which is another one
        self.check_slow = False
        self.check_reply = '{"problems": []}'
        self.gemini_parts = [{"text": "secret thinking", "thought": True}, {"text": "They could sort enquiries."}]

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        if request.url.host == "crm.test":
            if self.crm_down:
                raise httpx.ConnectError("refused")
            slug, _, rest = request.url.path.removeprefix("/api/crm/w/").partition("/")
            if request.method == "POST":
                if self.on_write:
                    self.on_write(rest)
                if self.write_status != 200:
                    return httpx.Response(self.write_status)
                return httpx.Response(200, json=self.told if rest == "agents/notice" else {"queued": self.queued})
            if rest == "ai":
                return httpx.Response(200, json=self.inbox_ai)
            if rest and self.reads_status != 200:
                return httpx.Response(self.reads_status)
            if rest == "inbox/conversations":
                return httpx.Response(200, json={"items": self.conversations, "total": len(self.conversations)})
            if rest == "agents/outcomes":
                days = int(request.url.params["days"])
                return httpx.Response(200, json={
                    "days": days, "currency": "GBP", "creditDays": 14, "replies": self.outcomes})
            if rest == "dashboard":
                return httpx.Response(200, json=dashboard(int(request.url.params["days"])))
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
        if "gemini-3.1-flash-lite" in request.url.path and self.ai_status == 200:
            if self.check_slow:
                raise httpx.ReadTimeout("too slow")
            if self.check_status != 200:
                return httpx.Response(self.check_status)
            return httpx.Response(200, json={
                "candidates": [{"content": {"parts": [{"text": self.check_reply}]}}],
                "usageMetadata": {"promptTokenCount": 1000, "candidatesTokenCount": 100},
            })
        if self.ai_status != 200:
            return httpx.Response(self.ai_status, text="provider detail that users must not see")
        if request.url.host == "api.anthropic.com":
            return httpx.Response(200, json={
                "content": [{"type": "text", "text": "They could book viewings."}],
                "usage": {"input_tokens": 1000, "output_tokens": 100},
            })
        parts = [{"text": self.replies.pop(0)}] if self.replies else self.gemini_parts
        return httpx.Response(200, json={
            "candidates": [{"content": {"parts": parts}}],
            "usageMetadata": {"promptTokenCount": 1000, "candidatesTokenCount": 60, "thoughtsTokenCount": 40},
        })


    def writes(self, path: str = "") -> list[dict]:
        """What the CRM was asked to change or send."""
        sent = [r for r in self.requests if r.url.host == "crm.test" and r.method == "POST" and path in r.url.path]
        return [json.loads(r.content or b"{}") for r in sent]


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
