"""Who gets in: the gateway key, the access token, and workspace membership."""

import time

import pytest
from pydantic import ValidationError

from app.config import Settings

from .conftest import INTERNAL_KEY, SIGNING_KEY, headers, token

PING = "/api/agents/ping"
STATUS = "/api/agents/w/harbourline/status"


def test_health_is_open(client):
    assert client.get("/health").json() == {"status": "ok"}


@pytest.mark.parametrize("key", [None, "", "wrong-key-wrong-key", "caf\u00e9".encode()])
def test_a_call_around_the_gateway_is_refused_even_with_a_good_token(client, key):
    sent = {"Authorization": f"Bearer {token()}"}
    if key is not None:
        sent["X-Internal-Key"] = key
    res = client.get(PING, headers=sent)
    assert res.status_code == 401
    assert "gateway" in res.json()["detail"]


def test_ping_names_the_user_and_roles(client):
    res = client.get(PING, headers=headers())
    assert res.json() == {"service": "agents", "user": "ava@growthdesk.test", "roles": ["Admin"]}


def test_several_roles_arrive_as_a_list(client):
    assert client.get(PING, headers=headers(token(["Agent", "Viewer"]))).json()["roles"] == ["Agent", "Viewer"]


@pytest.mark.parametrize("bad", [
    {"key": "another-signing-key-that-is-32-bytes-long!!"},
    {"iss": "someone-else"},
    {"aud": "another-api"},
    {"exp": int(time.time()) - 120},
    {"exp": None},
])
def test_a_bad_token_is_refused(client, bad):
    assert client.get(PING, headers=headers(token(**bad))).status_code == 401


def test_no_token_and_unsigned_token_are_refused(client):
    unsigned = "eyJhbGciOiJub25lIn0." + token().split(".")[1] + "."
    assert client.get(PING, headers={"X-Internal-Key": INTERNAL_KEY}).status_code == 401
    assert client.get(PING, headers=headers(unsigned)).status_code == 401


def test_a_token_without_a_known_role_is_forbidden(client):
    assert client.get(PING, headers=headers(token("Visitor"))).status_code == 403


def test_status_asks_the_crm_as_the_same_user(client, outside):
    sent = headers(**{"X-Correlation-Id": "abc-123"})
    res = client.get(STATUS, headers=sent)
    assert res.status_code == 200
    assert res.json()["workspace"] == "Harbourline Estates"
    assert res.json()["ai"] == {
        "on": True, "provider": "Gemini", "model": "gemini-3.5-flash-lite", "checker": "gemini-3.1-flash-lite",
    }
    to_crm = outside.requests[0]
    assert to_crm.headers["Authorization"] == sent["Authorization"]
    assert to_crm.headers["X-Correlation-Id"] == "abc-123"
    assert "X-Internal-Key" not in to_crm.headers  # the CRM decides from the user, not from a service key
    assert res.headers["X-Correlation-Id"] == "abc-123"


@pytest.mark.parametrize("slug", ["northpaw", "a%2Fb", "..%2Fworkspaces", "x" * 61])
def test_a_workspace_that_is_not_yours_is_not_found(client, slug):
    assert client.get(f"/api/agents/w/{slug}/status", headers=headers()).status_code == 404


def test_an_odd_workspace_name_never_reaches_the_crm(client, outside):
    client.get("/api/agents/w/har%20bour/status", headers=headers())
    assert outside.requests == []


def test_crm_trouble_is_a_clear_502(client, outside):
    outside.crm_status = 500
    assert client.get(STATUS, headers=headers()).status_code == 502
    outside.crm_down = True
    res = client.get(STATUS, headers=headers())
    assert res.status_code == 502
    assert "CRM" in res.json()["detail"]


def test_an_unexpected_error_hides_its_details(client):
    client.app.state.crm = None
    res = client.get(STATUS, headers=headers())
    assert res.status_code == 500
    assert "NoneType" not in res.text
    assert res.json()["correlationId"] == res.headers["X-Correlation-Id"]


@pytest.mark.parametrize("missing", ["jwt_signing_key", "internal_key"])
def test_the_service_will_not_start_with_a_missing_or_short_key(missing, monkeypatch):
    monkeypatch.delenv(missing.upper(), raising=False)
    keys = {"jwt_signing_key": SIGNING_KEY, "internal_key": INTERNAL_KEY}
    with pytest.raises(ValidationError) as error:
        Settings(**(keys | {missing: "tiny-key"}))
    assert "tiny-key" not in str(error.value)  # it would end up in the log
