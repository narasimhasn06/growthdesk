"""Day 29: the agents' scores, counted from what people did with their work."""

import json
from datetime import UTC, datetime, timedelta

import psycopg
import pytest

from app.evaluation import log as prompt_log
from app.scores import DRAFT_WAIT, by_triage, rate, replies

from .conftest import conversation, headers, token
from .test_checker import found
from .test_control import SEAT, answer, level, report, waiting
from .test_team import choose, run

URL = "/api/agents/w/harbourline/scores"


def reply(status="Approved", conversation_id="c1", at=None, **changes):
    return {
        "conversationId": conversation_id, "createdAt": (at or datetime.now(UTC)).isoformat(), "status": status,
        "sent": status in ("Approved", "Edited"), "answered": False, "bookings": 0, "won": 0, "wonValue": 0,
    } | changes


def read(client, who=None, days=30):
    res = client.get(URL, params={"days": days}, headers=headers(who))
    assert res.status_code == 200, res.text
    return res.json()


def of(body, agent):
    return next(a for a in body["agents"] if a["agent"] == agent)


# ---- the counting ----


def test_a_percentage_needs_enough_judged_work():
    assert rate(4, 4) is None
    assert rate(4, 5) == 80


def test_the_way_of_the_replies():
    got = replies([
        reply(answered=True, bookings=1), reply("Edited", won=1, wonValue=250000), reply("Edited"), reply("Approved"),
        reply("Rejected"), reply("HeldBack"), reply("Superseded"), reply("Pending"),
    ])
    assert (got["written"], got["asWritten"], got["edited"], got["rejected"], got["heldBack"]) == (8, 2, 2, 1, 1)
    assert got["usedPercent"] == 67  # 4 of 6: nobody judged the replaced one and the waiting one
    assert (got["sent"], got["answered"], got["bookings"], got["won"], got["wonValue"]) == (4, 1, 1, 1, 250000)


def test_a_reply_is_triages_when_it_came_soon_after_triage_asked():
    at = datetime(2026, 12, 27, 9, tzinfo=UTC)
    rows = [reply(at=at + timedelta(minutes=1)), reply(at=at - timedelta(minutes=1)),
            reply(at=at + DRAFT_WAIT * 2), reply(conversation_id="c2", at=at)]
    mine, others = by_triage(rows, [{"conversation": "c1", "at": at}])
    assert mine == rows[:1]
    assert others == rows[1:]


# ---- the endpoint, against Postgres ----


def test_nothing_done_yet(kb):
    body = read(kb)
    assert [a["agent"] for a in body["agents"]] == ["manager", "triage", "research", "reporting"]
    assert of(body, "triage") == {
        "agent": "triage", "tasks": 0, "failed": 0, "heldBack": 0, "alone": 0, "approved": 0, "declined": 0,
        "unanswered": 0, "waiting": 0, "approvedPercent": None, "costUsd": 0}
    assert body["replies"]["triage"]["written"] == 0


def test_triage_gets_the_credit_for_the_replies_it_asked_for(kb, outside):
    level(kb, "triage", "alone")
    waiting(outside, "Priya Shah")
    done = run(kb, "Who is waiting?")
    assert done["actions"][0]["status"] == "Done"
    outside.outcomes = [
        reply("Edited", conversation("Priya Shah", datetime.now(UTC))["id"], answered=True, bookings=1), reply()]
    body = read(kb, days=7)
    assert (body["days"], body["currency"]) == (7, "GBP")
    hers, others = body["replies"]["triage"], body["replies"]["inbox"]
    assert (hers["written"], hers["edited"], hers["answered"], hers["bookings"]) == (1, 1, 1, 1)
    assert (others["written"], others["asWritten"]) == (1, 1)
    assert (of(body, "triage")["tasks"], of(body, "triage")["alone"]) == (1, 1)
    assert of(body, "reporting")["tasks"] == 0
    assert of(body, "manager")["costUsd"] > 0


def test_a_yes_a_no_and_a_text_held_back_are_counted(kb, outside):
    report(outside)
    answer(kb, run(kb, "Weekly report")["actions"][0])
    report(outside)
    answer(kb, run(kb, "Weekly report")["actions"][0], yes=False)
    report(outside, "There were 12 new leads, thanks to the campaign.")
    outside.check_reply = found(("1.text", "thanks to the campaign", "The numbers give no cause."))
    run(kb, "Weekly report")
    body = read(kb)
    got = of(body, "reporting")
    assert (got["tasks"], got["approved"], got["declined"], got["waiting"], got["heldBack"]) == (3, 1, 1, 1, 1)
    assert got["approvedPercent"] is None  # two answers are too few to judge by
    assert of(body, "manager")["heldBack"] == 0
    assert body["checkerCostUsd"] > 0


def test_a_checkers_objection_counts_for_the_agent_it_is_about(kb, outside):
    waiting(outside, "Priya Shah")
    steps = [{"customer": 1, "next": "Offer a refund"}]
    outside.replies[1] = json.dumps({"summary": "Customer 1 first.", "steps": steps})
    outside.check_reply = found(("1.next.1", "refund", "No refund is mentioned."))
    run(kb, "Who is waiting?")
    body = read(kb)
    assert (of(body, "triage")["heldBack"], of(body, "manager")["heldBack"]) == (1, 0)


def test_a_failed_read_counts_as_failed(kb, outside):
    outside.reads_status = 500
    outside.replies = [choose("reporting"), choose("finish")]
    run(kb, "Weekly report")
    outside.reads_status = 200
    assert of(read(kb), "reporting")["failed"] == 1


def test_a_seat_sees_its_own_a_viewer_everything_and_old_work_drops_out(kb, outside, database):
    report(outside)
    run(kb, "Weekly report")
    outside.workspace_role = "Seat"
    assert of(read(kb, SEAT), "reporting")["tasks"] == 0
    outside.workspace_role = "Viewer"
    assert of(read(kb, token("Viewer", sub="u3")), "reporting")["tasks"] == 1
    with psycopg.connect(database, autocommit=True) as conn:
        conn.execute("UPDATE agents.runs SET started_at = now() - interval '9 days'")
    assert of(read(kb, days=7), "reporting")["tasks"] == 0
    assert of(read(kb, days=30), "reporting")["tasks"] == 1


def test_the_log_of_prompt_changes_is_shown_newest_first(kb, monkeypatch):
    entry = {"date": "2026-12-27", "prompt": "checker", "what": "First measurement", "model": "m", "rounds": 2,
             "before": None, "after": {"score": 86, "wrong": ["secret detail"]}, "accepted": None}
    newer = entry | {"what": "Told the day", "before": {"score": 86}, "after": {"score": 93}}
    monkeypatch.setattr(prompt_log, "read", lambda: [entry, newer])
    got = read(kb)["prompts"]
    assert [(p["before"], p["after"]) for p in got] == [(86, 93), (None, 86)]
    assert "secret detail" not in str(got)


@pytest.mark.parametrize(("who", "status"), [(None, 200), ("bad", 401)])
def test_the_scores_need_a_sign_in(kb, who, status):
    assert kb.get(URL, headers=headers(who)).status_code == status


def test_without_the_crm_there_are_no_scores(kb, outside):
    outside.crm_down = True
    assert kb.get(URL, headers=headers()).status_code == 502
