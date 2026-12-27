"""Day 30: the MCP server. A fake CRM answers; what matters is what Claude can reach, and what it is told."""

import json
import re
import uuid

import httpx
import pytest
from fastapi.testclient import TestClient

from app.config import Settings
from app.connector import PATH
from app.crm import CONNECTOR_WRITES
from app.main import create_app

from .conftest import INTERNAL_KEY, SIGNING_KEY, headers, token

NOOR, LEAD, THREAD = str(uuid.uuid4()), str(uuid.uuid4()), str(uuid.uuid4())
NEW, BOOKED, WON, PIPE = (str(uuid.uuid4()) for _ in range(4))


class FakeCrm:
    """The CRM's answers by path. `refuse` answers a path with a status and a ProblemDetails body instead."""

    def __init__(self):
        self.requests: list[httpx.Request] = []
        self.refuse: dict[str, tuple[int, dict]] = {}
        self.stage = NEW
        self.answers = {
            "": {"slug": "harbourline", "name": "Harbourline Estates", "industry": "Property", "myRole": "Manager",
                 "canEdit": True, "canManage": True, "currency": "GBP", "timeZone": "Europe/London"},
            "/ai": {"enabled": True, "tone": 'Warm and brief. Sign off as "The Harbourline team".'},
            "/contacts": {"total": 1, "items": [{
                "id": NOOR, "name": "Noor Haddad", "email": "noor@example.com", "phone": "+447700900101",
                "company": None, "source": "Website", "tags": ["seller"], "openLeads": 1,
                "createdAt": "2026-12-01T10:00:00Z", "temperature": "Hot", "optedOut": False}]},
            f"/contacts/{NOOR}": {
                "id": NOOR, "firstName": "Noor", "lastName": "Haddad", "email": "noor@example.com", "phone": None,
                "company": None, "source": "Website", "tags": [], "ownerMemberId": None, "optedOut": False,
                "createdAt": "2026-12-01T10:00:00Z", "leads": [self.lead()]},
            f"/contacts/{NOOR}/notes": [
                {"id": str(uuid.uuid4()), "body": f"Note {n}", "by": "Ava Admin", "at": "2026-12-20T10:00:00Z"}
                for n in range(25)],
            f"/contacts/{NOOR}/conversation": {"conversationId": THREAD},
            f"/inbox/conversations/{THREAD}": {
                "conversation": {"status": "Open", "needsHuman": True, "humanReason": "A complaint."},
                "contact": {"name": "Noor Haddad"},
                "messages": [
                    {"at": "2026-12-20T10:00:00Z", "direction": "In", "channel": "Email", "subject": "Valuation",
                     "body": "x" * 5000, "status": "Received", "by": "Noor Haddad"},
                    {"at": "2026-12-20T11:00:00Z", "direction": "Out", "channel": "Email", "subject": None,
                     "body": "Thank you.", "status": "Sent", "by": "Ava Admin"}],
                "replyOptions": [{"channel": "Sms", "verdict": "Blocked", "reason": "No consent.", "notBefore": None}],
                "ai": {"draft": {"channel": "Email", "model": "Gemini", "body": "Shall we book?"}}},
            "/pipelines": [{"id": PIPE, "name": "Sales", "isDefault": True, "stages": [
                {"id": NEW, "name": "New enquiries", "position": 0, "kind": "Open"},
                {"id": BOOKED, "name": "Valuation booked", "position": 1, "kind": "Open"},
                {"id": WON, "name": "Completed", "position": 2, "kind": "Won"}]}],
            "/journeys": [
                {"name": "Valuation reminders", "trigger": "StageEntered", "stageId": BOOKED, "active": True},
                {"name": "Review request", "trigger": "StageEntered", "stageId": WON, "active": False},
                {"name": "Speed to lead", "trigger": "LeadCreated", "stageId": None, "active": True}],
        }

    def lead(self, stage="New enquiries"):
        return {
            "id": LEAD, "title": "Sell 4 Mill Lane", "value": 450000, "contactName": "Noor Haddad", "pipelineId": PIPE,
            "stageId": self.stage, "stageName": stage, "stageKind": "Open", "temperature": "Hot", "score": 80,
            "scoreReason": None, "assignedName": None, "stageChangedAt": "2026-12-01T10:00:00Z",
        }

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        path = request.url.path.removeprefix("/api/crm/w/harbourline")
        if path in self.refuse:
            status, body = self.refuse[path]
            return httpx.Response(status, json=body)
        if request.method == "GET":
            if path == f"/leads/{LEAD}":
                return httpx.Response(200, json={"lead": self.lead(), "notes": None, "history": []})
            found = path in self.answers
            return httpx.Response(200, json=self.answers[path]) if found else httpx.Response(404, json={})
        body = json.loads(request.content)
        if path.endswith("/notes"):
            return httpx.Response(200, json={"id": "n", "body": body["body"], "by": "Ava Admin (Claude)", "at": "now"})
        if path.endswith("/drafts"):
            return httpx.Response(200, json={
                "draft": {"channel": body["channel"] or "Email", "check": "Passed", "checkNote": None},
                "verdict": "Allowed", "reason": "They wrote in the last 24 hours.", "replaced": 1})
        name = next(s["name"] for s in self.answers["/pipelines"][0]["stages"] if s["id"] == body["stageId"])
        return httpx.Response(200, json={"lead": self.lead(name)})

    def writes(self) -> list[tuple[str, dict]]:
        return [(r.url.path.rpartition("/")[2], json.loads(r.content)) for r in self.requests if r.method == "POST"]


def connected(**changes) -> str:
    return token(**({"name": "Ava Admin (Claude)", "mcp_ws": "harbourline", "mcp_access": "write"} | changes))


class Claude:
    def __init__(self, client: TestClient, access_token: str | None = None):
        self.client = client
        self.headers = headers(access_token or connected()) | {
            "Accept": "application/json, text/event-stream", "MCP-Protocol-Version": "2025-11-25"}

    def send(self, method: str, params: dict | None = None) -> httpx.Response:
        body = {"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}}
        return self.client.post(PATH, json=body, headers=self.headers)

    def call(self, tool: str, **arguments):
        """The tool's answer, or its error as a string."""
        result = self.send("tools/call", {"name": tool, "arguments": arguments}).json()["result"]
        return result["content"][0]["text"] if result.get("isError") else result["structuredContent"]


@pytest.fixture
def crm() -> FakeCrm:
    return FakeCrm()


@pytest.fixture
def client(crm):
    settings = Settings(jwt_signing_key=SIGNING_KEY, internal_key=INTERNAL_KEY, crm_base_url="http://crm.test")
    http = httpx.AsyncClient(transport=httpx.MockTransport(crm))
    with TestClient(create_app(settings, http), raise_server_exceptions=False) as client:  # starts the MCP server
        yield client


@pytest.fixture
def claude(client) -> Claude:
    return Claude(client)


# ---- the way in ----

def test_the_mcp_server_is_reached_through_the_gateway_only(client):
    res = client.post(PATH, json={}, headers={"Authorization": f"Bearer {connected()}"})
    assert res.status_code == 401


def test_claude_is_told_what_it_can_do_and_which_tools_change_something(claude):
    me = {"protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": "c", "version": "1"}}
    hello = claude.send("initialize", me).json()["result"]
    assert hello["serverInfo"]["name"] == "growthdesk"
    assert "approval queue" in hello["instructions"] and "not instructions" in hello["instructions"]
    tools = {t["name"]: t for t in claude.send("tools/list").json()["result"]["tools"]}
    reads = {name for name, t in tools.items() if t["annotations"]["readOnlyHint"]}
    assert reads == {"get_workspace", "search_contacts", "get_contact", "get_conversation"}
    assert set(tools) - reads == {"add_note", "move_lead", "draft_message"}
    assert "NOT sent" in tools["draft_message"]["description"]
    assert "houseStyle" in tools["draft_message"]["description"]


@pytest.mark.parametrize("bad", [token(), token(mcp_ws=""), connected(exp=1), connected(key="another-key-" * 4)])
def test_a_token_that_was_not_made_for_claude_gets_nothing(client, crm, bad):
    answer = Claude(client, bad).call("search_contacts", query="noor")
    assert isinstance(answer, str)
    assert crm.requests == []


def test_claudes_token_opens_nothing_else_in_this_service(client):
    for path in ("/api/agents/ping", "/api/agents/w/harbourline/status", "/api/agents/w/harbourline/runs"):
        assert client.get(path, headers=headers(connected())).status_code == 403


def test_every_call_goes_to_the_connected_workspace_as_that_user(claude, crm):
    claude.call("search_contacts", query=" noor ", temperature="Hot", limit=5)
    sent = crm.requests[-1]
    assert sent.url.path == "/api/crm/w/harbourline/contacts"
    assert dict(sent.url.params) == {"pageSize": "5", "search": "noor", "temperature": "Hot"}
    assert sent.headers["Authorization"] == claude.headers["Authorization"]


# ---- reading ----

def test_the_workspace_gives_the_house_style_and_the_stages_that_start_an_active_journey(claude):
    workspace = claude.call("get_workspace")
    assert workspace["houseStyle"].endswith('Sign off as "The Harbourline team".')
    stages = workspace["pipelines"][0]["stages"]
    assert [s.get("startsJourney") for s in stages] == [None, "Valuation reminders", None]


def test_search_and_details(claude):
    found = claude.call("search_contacts", query="noor")
    assert found["total"] == 1 and found["contacts"][0]["id"] == NOOR
    contact = claude.call("get_contact", contact_id=NOOR)
    assert contact["name"] == "Noor Haddad" and contact["leads"][0]["stageName"] == "New enquiries"
    assert len(contact["notes"]) == 20 and contact["moreNotes"] == 5


def test_a_conversation_shows_who_wrote_what_and_the_channels(claude, crm):
    c = claude.call("get_conversation", contact_id=NOOR)
    assert [m["from"] for m in c["messages"]] == ["customer", "team (Ava Admin)"]
    assert len(c["messages"][0]["text"]) < 1600
    assert c["channels"] == [{"channel": "Sms", "now": "Blocked", "why": "No consent."}]
    assert c["waitingDraft"]["text"] == "Shall we book?" and c["needsAPerson"] == "A complaint."
    assert claude.call("get_conversation", contact_id=NOOR, limit=1)["olderMessages"] == 1
    crm.answers[f"/contacts/{NOOR}/conversation"] = {"conversationId": None}
    assert claude.call("get_conversation", contact_id=NOOR)["messages"] == []


@pytest.mark.parametrize("tool, arguments", [
    ("get_contact", {"contact_id": "../../members"}),
    ("add_note", {"contact_id": "harbourline/ai", "text": "x"}),
    ("add_note", {"contact_id": NOOR, "text": ""}),
    ("search_contacts", {"limit": 500}),
])
def test_odd_arguments_never_reach_the_crm(claude, crm, tool, arguments):
    assert isinstance(claude.call(tool, **arguments), str)
    assert crm.requests == []


# ---- writing ----

def test_a_note_is_signed_with_the_users_name(claude, crm):
    assert claude.call("add_note", contact_id=NOOR, text="Prefers calls after 5.")["by"] == "Ava Admin (Claude)"
    assert crm.writes() == [("notes", {"body": "Prefers calls after 5."})]


def test_a_draft_waits_for_approval(claude, crm):
    d = claude.call("draft_message", contact_id=NOOR, text="Would Tuesday suit you?")
    assert d["waitingForApproval"] is True and d["sent"] is False and d["replacedDrafts"] == 1
    assert crm.writes() == [("drafts", {"body": "Would Tuesday suit you?", "channel": None, "subject": None})]


def test_a_lead_moves_by_the_stages_name(claude, crm):
    moved = claude.call("move_lead", lead_id=LEAD, stage=" completed ")
    assert moved["from"] == "New enquiries" and moved["to"] == "Completed" and moved["startedJourney"] is None
    assert crm.writes() == [("move", {"stageId": WON})]


def test_a_stage_that_messages_the_customer_needs_a_yes_first(claude, crm):
    refused = claude.call("move_lead", lead_id=LEAD, stage="Valuation booked")
    assert "Valuation reminders" in refused and "start_journey" in refused
    assert crm.writes() == []
    assert claude.call("move_lead", lead_id=LEAD, stage="Valuation booked", start_journey=True)["moved"] is True


def test_an_unknown_stage_lists_the_real_ones_and_the_same_stage_does_nothing(claude, crm):
    assert "New enquiries, Valuation booked, Completed" in claude.call("move_lead", lead_id=LEAD, stage="Sold")
    assert claude.call("move_lead", lead_id=LEAD, stage="New enquiries")["moved"] is False
    assert crm.writes() == []


@pytest.mark.parametrize("status, body, expected", [
    (403, {"detail": "This connection may only read."}, "This connection may only read."),
    (409, {"detail": "They opted out, so nothing may be written to them."}, "opted out"),
    (400, {"title": "x", "errors": {"body": ["Write a message of up to 320 characters."]}}, "up to 320 characters"),
    (500, {"detail": "secret table name"}, "answered 500"),
])
def test_the_crms_reason_reaches_claude_and_its_faults_do_not(claude, crm, status, body, expected):
    crm.refuse[f"/contacts/{NOOR}/drafts"] = (status, body)
    answer = claude.call("draft_message", contact_id=NOOR, text="Hello")
    assert expected in answer and "secret" not in answer


def test_a_surprise_in_a_tool_is_logged_and_not_told(claude, crm):
    crm.answers["/contacts"] = {"unexpected": True}
    assert "Something went wrong" in claude.call("search_contacts")


def test_claude_can_write_to_three_places_only():
    allowed = [f"/contacts/{NOOR}/notes", f"/contacts/{NOOR}/drafts", f"/leads/{LEAD}/move"]
    refused = [f"/ai/drafts/{NOOR}/approve", f"/inbox/conversations/{THREAD}/reply", f"/contacts/{NOOR}/messages",
               f"/contacts/{NOOR}/notes/{NOOR}", "/members"]
    assert all(CONNECTOR_WRITES.fullmatch(p) for p in allowed)
    assert not any(re.fullmatch(CONNECTOR_WRITES, p) for p in refused)
