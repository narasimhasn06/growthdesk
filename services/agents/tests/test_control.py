"""Day 28: what the agents may do, who says yes, the stop switch, and telling the team about a failure."""

import json
import time
from datetime import UTC, datetime, timedelta

import psycopg
import pytest

from app.actions import MAX_DRAFTS, propose
from app.crm import CrmClient

from .conftest import conversation, headers, token
from .test_team import RUNS, choose, log_of, run

WS = "/api/agents/w/harbourline"
SEAT = token("Agent", sub="u2", email="ben@growthdesk.test")


def level(client, agent, value, who=None):
    return client.put(f"{WS}/control/levels/{agent}", headers=headers(who), json={"level": value})


def switch(client, what, who=None):
    return client.post(f"{WS}/control/{what}", headers=headers(who))


def control(client):
    return client.get(f"{WS}/control", headers=headers()).json()


def answer(client, action, yes=True, who=None):
    return client.post(f"{WS}/actions/{action['id']}/{'approve' if yes else 'decline'}", headers=headers(who))


def again(client, body, who=None):
    return client.get(f"{RUNS}/{body['id']}", headers=headers(who)).json()


def until(check):
    for _ in range(200):
        if found := check():
            return found
        time.sleep(0.02)
    pytest.fail("It didn't happen")


def report(outside, text="There were 12 new leads."):
    outside.replies = [choose("reporting"), text, choose("finish")]


def waiting(outside, *names, **changes):
    outside.conversations = [conversation(n, datetime.now(UTC) - timedelta(hours=2), **changes) for n in names]
    summary = json.dumps({"summary": "Customer 1 comes first.", "steps": []})
    outside.replies = [choose("triage"), summary, choose("finish")]


# ---- the parts that need no database ----


def test_rules_choose_the_actions():
    triage = {"agent": "triage", "failed": False, "drafts": [{"id": str(n), "name": f"N{n}"} for n in range(9)]}
    asked = {"agent": "research", "failed": False, "sources": [], "instruction": "Do you do boats?"}
    found = propose([triage, asked, asked | {"sources": [1]}, asked | {"failed": True}], "Passed")
    assert [p.kind for p in found] == ["drafts", "gap"]
    assert len(found[0].payload["conversations"]) == MAX_DRAFTS
    assert "\u201cDo you do boats?\u201d" in found[1].payload["text"]


def test_a_question_with_a_link_is_not_passed_on():
    asked = {"agent": "research", "failed": False, "sources": [], "instruction": "What is on www.evil.example?"}
    assert propose([asked], None) == []


@pytest.mark.parametrize("path", [
    "/inbox/conversations/3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90/reply", "/ai/drafts/x/approve", "/contacts",
    "/agents/notice/../../ai", "/inbox/conversations/../analyze",
])
def test_nothing_else_can_be_written(path):
    with pytest.raises(ValueError, match="may not write"):
        CrmClient(None, "http://crm.test").post("harbourline", path, None, "x").send(None)


# ---- the levels ----


def test_every_agent_asks_first_until_a_manager_says_otherwise(kb):
    body = control(kb)
    assert body["stopped"] is False
    assert {a["agent"]: a["level"] for a in body["agents"]} == dict.fromkeys(("triage", "research", "reporting"), "ask")
    assert level(kb, "reporting", "alone").status_code == 200
    after = level(kb, "triage", "never").json()
    assert [a["level"] for a in after["agents"]] == ["never", "ask", "alone"]
    assert [h["what"] for h in after["history"]] == ["Triage only reads", "Reporting acts alone"]
    assert after["history"][0]["who"] == "ava@growthdesk.test"


def test_only_a_manager_sets_levels_and_only_known_ones(kb, outside):
    assert level(kb, "manager", "alone").status_code == 404
    assert level(kb, "triage", "always").status_code == 400
    for role in ("Seat", "Viewer"):
        outside.workspace_role = role
        assert level(kb, "triage", "alone").status_code == 403


def test_ask_first_sends_nothing_until_yes_and_then_exactly_what_was_shown(kb, outside):
    report(outside)
    body = run(kb, "Weekly report")
    [action] = body["actions"]
    assert (action["agent"], action["status"]) == ("reporting", "Waiting")
    assert action["preview"].startswith("There were 12 new leads.\n\nPeriod: last 7 days\nNew leads: 12")
    assert outside.writes() == []
    assert kb.get(RUNS, headers=headers()).json()[0]["waiting"] == 1

    assert answer(kb, action).status_code == 200
    [sent] = outside.writes("agents/notice")
    assert sent["body"] == action["preview"]
    assert sent["text"] == "Report, last 7 days. There were 12 new leads."
    after = again(kb, body)
    done = after["actions"][0]
    assert (done["status"], done["result"], done["decidedBy"]) == ("Done", "Sent by Telegram.", "ava@growthdesk.test")
    assert log_of(after)[-3:] == [("reporting", "Asks first"), ("reporting", "Approved"), ("reporting", "Did it")]
    assert answer(kb, action).status_code == 409  # a second press does nothing
    assert len(outside.writes()) == 1


def test_no_is_final(kb, outside):
    report(outside)
    [action] = (body := run(kb, "Weekly report"))["actions"]
    assert answer(kb, action, yes=False).status_code == 200
    assert answer(kb, action).status_code == 409
    assert again(kb, body)["actions"][0]["status"] == "Declined"
    assert outside.writes() == []


def test_alone_acts_at_once(kb, outside):
    level(kb, "reporting", "alone")
    report(outside)
    body = run(kb, "Weekly report")
    [action] = body["actions"]
    assert (action["status"], action["decidedBy"]) == ("Done", None)
    assert len(outside.writes("agents/notice")) == 1
    assert log_of(body)[-2:] == [("reporting", "Acts alone"), ("reporting", "Did it")]


def test_a_text_nobody_could_check_never_goes_out_alone(kb, outside):
    level(kb, "reporting", "alone")
    report(outside)
    outside.check_reply = "I think it is fine"
    body = run(kb, "Weekly report")
    assert body["checked"] == "Unchecked"
    assert body["actions"][0]["status"] == "Waiting"
    assert outside.writes() == []


def test_a_text_that_was_held_back_is_not_sent_but_its_numbers_are(kb, outside):
    level(kb, "reporting", "alone")
    report(outside, "12 new leads, thanks to the spring campaign.")
    outside.check_reply = json.dumps({"problems": [
        {"part": "1.text", "quote": "thanks to the spring campaign", "why": "No cause is given.", "rule": 7}]})
    run(kb, "Weekly report")
    [sent] = outside.writes("agents/notice")
    assert "spring" not in str(sent)
    assert "New leads: 12" in sent["text"]


def test_never_only_reads(kb, outside):
    level(kb, "reporting", "never")
    report(outside)
    body = run(kb, "Weekly report")
    assert body["answer"] == "There were 12 new leads."
    assert body["actions"] == []
    assert log_of(body)[-1] == ("reporting", "Not allowed")


def test_triage_asks_for_the_missing_replies_only(kb, outside):
    level(kb, "triage", "alone")
    waiting(outside, "Ann Lee", "Bo Diaz")
    outside.conversations += [
        conversation("Has One", datetime.now(UTC), hasDraft=True),
        conversation("Angry One", datetime.now(UTC), needsHuman=True), conversation("Junk", datetime.now(UTC),
                                                                                    aiCategory="Spam")]
    body = run(kb, "Who is waiting?")
    assert body["actions"][0]["label"].endswith("for 2 customers: Ann Lee, Bo Diaz")
    assert len(outside.writes("analyze")) == 2
    waiting(outside, "Ann Lee", "Bo Diaz")  # still there an hour later: they aren't asked for again
    second = run(kb, "Who is waiting?")
    assert second["actions"] == []
    assert second["steps"][-1]["detail"].endswith("already asked for today")
    assert len(outside.writes("analyze")) == 2


def test_no_replies_are_asked_for_when_the_inbox_makes_none(kb, outside):
    outside.inbox_ai["suggestReplies"] = False
    waiting(outside, "Ann Lee")
    body = run(kb, "Who is waiting?")
    assert body["actions"] == []
    assert "suggested replies are off" in body["steps"][-1]["detail"]


def test_a_question_without_an_answer_is_offered_to_the_team(kb, outside):
    outside.replies = [choose("research", "Do you sell boats?"), choose("finish")]
    [action] = run(kb, "Do we sell boats?")["actions"]
    assert action["preview"].startswith("The documents don't answer this question: \u201cDo you sell boats?\u201d")


def test_an_offer_expires_after_a_day(kb, outside, database):
    report(outside)
    [action] = (body := run(kb, "Weekly report"))["actions"]
    with psycopg.connect(database, autocommit=True) as conn:
        conn.execute("UPDATE agents.actions SET created_at = now() - interval '25 hours'")
    assert again(kb, body)["actions"][0]["status"] == "Expired"
    assert answer(kb, action).status_code == 409
    assert kb.get(RUNS, headers=headers()).json()[0]["waiting"] == 0


def test_who_may_say_yes(kb, outside):
    report(outside)
    [action] = run(kb, "Weekly report")["actions"]
    outside.workspace_role = "Viewer"
    assert answer(kb, action, who=token("Viewer", sub="u9")).status_code == 403
    outside.workspace_role = "Seat"
    assert answer(kb, action, who=SEAT).status_code == 409  # someone else's run, which a seat can't see
    report(outside)
    [own] = run(kb, "Weekly report", SEAT)["actions"]
    assert answer(kb, own, who=SEAT).status_code == 200
    outside.workspace_role = "Manager"
    outside.workspaces["northpaw"] = "Northpaw Treats"
    other = f"/api/agents/w/northpaw/actions/{action['id']}/approve"
    assert kb.post(other, headers=headers()).status_code == 409


def test_a_yes_acts_as_the_person_who_said_it(kb, outside):
    report(outside)
    [action] = run(kb, "Weekly report")["actions"]
    carol = token(sub="u3", email="carol@growthdesk.test")
    answer(kb, action, who=carol)
    [sent] = [r for r in outside.requests if r.method == "POST" and r.url.host == "crm.test"]
    assert sent.headers["Authorization"] == f"Bearer {carol}"


# ---- the switch ----


def test_the_switch_ends_what_is_running_and_blocks_the_rest(kb, outside, monkeypatch):
    report(outside)
    [offer] = run(kb, "Weekly report")["actions"]
    monkeypatch.setattr("app.llm.WAITS", (30, 30))  # the next run hangs on a busy model
    outside.ai_status = 503
    run_id = kb.post(RUNS, headers=headers(), json={"task": "Weekly report"}).json()["id"]
    assert switch(kb, "stop").json()["stoppedBy"] == "ava@growthdesk.test"

    body = until(lambda: (b := again(kb, {"id": run_id}))["status"] != "Running" and b)
    assert (body["status"], body["answer"]) == ("Stopped", None)
    assert body["note"] == "The agents were stopped by ava@growthdesk.test before the team was done."
    assert kb.post(RUNS, headers=headers(), json={"task": "Weekly report"}).status_code == 409
    assert answer(kb, offer).status_code == 409
    told = until(lambda: outside.writes("agents/notice"))
    assert [t["text"] for t in told] == ["The AI agents were stopped by ava@growthdesk.test."]
    assert (told[0]["subject"], told[0]["body"]) == ("AI agents stopped", told[0]["text"])  # so it goes by email too
    until(lambda: control(kb)["history"][0]["what"] == "Team told. Sent by Telegram.")

    outside.ai_status = 200
    assert switch(kb, "start").json()["stopped"] is False
    assert answer(kb, offer).status_code == 200


def test_used_in_another_copy_it_stops_at_the_next_step(kb, outside, database):
    """This copy isn't told, so nothing is cancelled: the log finds out."""
    with psycopg.connect(database, autocommit=True) as conn:
        kb.get(f"{WS}/control", headers=headers())  # makes the tables

        def stop(_):
            conn.execute("INSERT INTO agents.controls (workspace, stopped, stopped_by) VALUES ('harbourline', true, "
                         "'ben') ON CONFLICT (workspace) DO UPDATE SET stopped = true, stopped_by = 'ben'")

        level(kb, "triage", "alone")
        waiting(outside, "Ann Lee", "Bo Diaz", "Cy Fox")
        outside.on_write = stop  # while the first of three replies is asked for
        body = run(kb, "Who is waiting?")
    assert body["status"] == "Stopped"
    assert len(outside.writes("analyze")) == 1
    assert body["actions"][0]["result"] == "Stopped after 1 of 3."


def test_other_workspaces_go_on(kb, outside):
    outside.workspaces["northpaw"] = "Northpaw Treats"
    kb.post("/api/agents/w/northpaw/control/stop", headers=headers())
    assert control(kb)["stopped"] is False
    report(outside)
    assert run(kb, "Weekly report")["status"] == "Done"


def test_a_seat_can_stop_but_only_a_manager_starts_again(kb, outside):
    outside.workspace_role = "Viewer"
    assert switch(kb, "stop").status_code == 403
    outside.workspace_role = "Seat"
    assert switch(kb, "stop", SEAT).status_code == 200
    assert switch(kb, "start", SEAT).status_code == 403
    assert switch(kb, "stop", SEAT).status_code == 200  # twice is no error, and is noted once
    outside.workspace_role = "Manager"
    assert [h["what"] for h in control(kb)["history"]].count("Stopped the agents") == 1


# ---- telling the team ----


def test_a_failure_is_told_to_the_team_without_the_task(kb, outside):
    outside.reads_status = 500
    outside.replies = [choose("reporting"), choose("finish")]
    body = run(kb, "Weekly report about Priya Shah")
    [told] = until(lambda: outside.writes("agents/notice"))
    assert told["text"].startswith("An agent task failed, in full or in part. Reporting: The CRM service answered 500")
    assert "Priya" not in str(told)
    assert (told["subject"], told["body"]) == ("AI agent task failed", told["text"])
    until(lambda: ("manager", "Alert") in log_of(again(kb, body)))


def test_an_action_that_fails_is_told_and_the_answer_stays(kb, outside):
    level(kb, "triage", "alone")
    waiting(outside, "Ann Lee")
    outside.queued = 0
    body = run(kb, "Who is waiting?")
    assert (body["status"], body["answer"]) == ("Done", "Ann Lee comes first.")
    assert body["actions"][0]["status"] == "Failed"
    [told] = until(lambda: outside.writes("agents/notice"))
    assert "Triage couldn't act: The inbox AI has too much waiting." in told["text"]


def test_a_fault_while_acting_does_not_cost_the_answer(kb, outside, monkeypatch):
    monkeypatch.setattr("app.actions.propose", lambda *_: 1 / 0)
    report(outside)
    body = run(kb, "Weekly report")
    assert (body["status"], body["answer"]) == ("Done", "There were 12 new leads.")
    assert "while acting" in until(lambda: outside.writes("agents/notice"))[0]["text"]


def test_a_team_that_cannot_be_told_is_in_the_log(kb, outside):
    outside.told = {"telegram": "Off", "slack": "Off", "email": "Off"}
    outside.reads_status = 500
    outside.replies = [choose("reporting"), choose("finish")]
    body = run(kb, "Weekly report")
    steps = until(lambda: (s := again(kb, body)["steps"])[-1]["action"] == "Failed" and s)
    assert steps[-1]["detail"].startswith("The team could not be told: Nobody was told: no Telegram")


def test_a_message_that_went_nowhere_is_a_failed_action(kb, outside):
    outside.told = {"telegram": "Failed: Telegram answered 400", "slack": "Off", "email": "Off"}
    report(outside)
    [action] = (body := run(kb, "Weekly report"))["actions"]
    answer(kb, action)
    failed = again(kb, body)["actions"][0]
    assert (failed["status"], failed["result"]) == ("Failed", "Telegram: Failed: Telegram answered 400")
