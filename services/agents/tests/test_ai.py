"""The AI test call: who may run it, what is sent, what it costs, and what happens when the provider fails."""

import json

from .conftest import headers

TEST = "/api/agents/w/harbourline/test"


def test_a_manager_gets_an_answer_with_tokens_and_cost(client, outside):
    body = client.post(TEST, headers=headers()).json()
    assert body["text"] == "They could sort enquiries."  # the model's thinking is left out
    assert (body["inputTokens"], body["outputTokens"]) == (1000, 100)  # thinking counts as output
    assert body["costUsd"] == 0.00055  # 1000 x $0.30 + 100 x $2.50, per million
    sent = outside.requests[-1]
    assert sent.headers["x-goog-api-key"] == "g-test"
    assert "Authorization" not in sent.headers  # the user's token never goes to the provider


def test_only_the_business_name_and_industry_are_sent(client, outside):
    client.post(TEST, headers=headers())
    sent = json.loads(outside.requests[-1].content)
    assert "Harbourline Estates (Property)" in sent["contents"][0]["parts"][0]["text"]
    assert "ava@" not in json.dumps(sent)


def test_claude_by_config(make_client, outside):
    client = make_client(ai_provider="claude", anthropic_api_key="a-test")
    body = client.post(TEST, headers=headers()).json()
    assert body["text"] == "They could book viewings."
    assert body["costUsd"] == 0.00015  # 1000 x $0.10 + 100 x $0.50, per million
    assert json.loads(outside.requests[-1].content)["model"] == "claude-haiku-5-5"


def test_seats_and_viewers_cannot_run_it(client, outside):
    for role in ("Seat", "Viewer"):
        outside.workspace_role = role
        assert client.post(TEST, headers=headers()).status_code == 403
    assert all(r.url.host == "crm.test" for r in outside.requests)  # nothing was spent


def test_ai_off_says_so(make_client):
    client = make_client(gemini_api_key="")
    assert client.get("/api/agents/w/harbourline/status", headers=headers()).json()["ai"]["on"] is False
    assert client.post(TEST, headers=headers()).status_code == 409


def test_a_provider_error_is_a_502_without_its_text(client, outside):
    outside.ai_status = 429
    res = client.post(TEST, headers=headers())
    assert res.status_code == 502
    assert "Gemini answered 429" in res.json()["detail"]
    assert "must not see" not in res.text


def test_an_empty_answer_is_a_502(client, outside):
    outside.gemini_parts = []
    assert client.post(TEST, headers=headers()).status_code == 502


def test_the_hourly_cap(make_client):
    client = make_client(ai_calls_per_hour=2)
    codes = [client.post(TEST, headers=headers()).status_code for _ in range(3)]
    assert codes == [200, 200, 429]


def test_a_busy_model_is_tried_again(client, outside):
    outside.busy = 2
    assert client.post(TEST, headers=headers()).status_code == 200
    assert sum(r.url.host != "crm.test" for r in outside.requests) == 3


def test_a_model_that_stays_busy_is_given_up_on(client, outside):
    outside.busy = 9
    res = client.post(TEST, headers=headers())
    assert (res.status_code, outside.busy) == (502, 6)
    assert "Gemini answered 503" in res.json()["detail"]


def test_our_own_quota_is_not_tried_again(client, outside):
    outside.ai_status = 429
    client.post(TEST, headers=headers())
    assert sum(r.url.host != "crm.test" for r in outside.requests) == 1
