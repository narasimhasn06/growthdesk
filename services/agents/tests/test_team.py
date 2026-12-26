"""The agent team: who works, what the model is sent, what is held back, and what the log says."""

import json
import time
from datetime import UTC, datetime, timedelta

import psycopg
import pytest

from app.specialists import period, report_facts, span, triage, with_names, without_name
from app.team import HeldBack, by_rules, checked, read_choice, read_triage

from .conftest import conversation, dashboard, headers, token

RUNS = "/api/agents/w/harbourline/runs"
NOW = datetime(2026, 12, 24, 9, 0, tzinfo=UTC)


def choose(agent, instruction="Do it.", why="it fits"):
    return json.dumps({"next": agent, "instruction": instruction, "why": why})


def run(client, task, who=None):
    """Starts a run and waits for its end."""
    res = client.post(RUNS, headers=headers(who), json={"task": task})
    assert res.status_code == 202, res.text
    for _ in range(200):
        body = client.get(f"{RUNS}/{res.json()['id']}", headers=headers(who)).json()
        if body["status"] != "Running":
            return body
        time.sleep(0.02)
    pytest.fail("The run didn't finish")


def log_of(body):
    return [(s["agent"], s["action"]) for s in body["steps"]]


# ---- the parts that need no database ----


def test_triage_puts_a_person_first_then_urgent_then_the_longest_wait():
    rows = [
        conversation("Short Wait", NOW - timedelta(minutes=5)),
        conversation("Long Wait", NOW - timedelta(hours=5)),
        conversation("Urgent One", NOW - timedelta(minutes=2), aiUrgency="High"),
        conversation("Angry One", NOW - timedelta(minutes=1), needsHuman=True, humanReason="a complaint."),
        conversation("Answered Already", NOW - timedelta(days=9), lastDirection="Out"),
        conversation("Opted Out", NOW - timedelta(days=9), optedOut=True),
    ]
    found = triage(rows, NOW)
    assert [w.name for w in found] == ["Angry One", "Urgent One", "Long Wait", "Short Wait"]
    assert found[0].why == "waiting 1 min, needs a person: a complaint"
    assert found[0].next == "Answer this one yourself."


def test_the_model_never_sees_a_name_an_email_a_number_or_a_link():
    text = "Priya Shah here, mail priya@example.com or ring +44 7700 900123, see https://evil.example/x"
    [w] = triage([conversation("Priya Shah", NOW, lastPreview=text)], NOW)
    for secret in ("Priya", "Shah", "example", "7700"):
        assert secret not in w.prompt
    assert w.prompt.startswith("[Customer 1]")


def test_names_go_out_as_whole_words_and_come_back_by_number():
    assert without_name("Ann asked about the annual fee", "Ann Lee") == "[name] asked about the annual fee"
    assert with_names("Customer 1, then [Customer 2], not Customer 12", ["Ann Lee", "Bo Diaz"]) == (
        "Ann Lee, then Bo Diaz, not Customer 12"
    )


@pytest.mark.parametrize(("text", "shown"), [
    ("Customer 1, 2, and 3 follow", "Ann, Bo, and Cy follow"),
    ("Customers 2 and 3 wait", "Bo and Cy wait"),
    ("Customer 1 and Customer 2", "Ann and Bo"),
    ("Customer 1 and 3 leads", "Ann and 3 leads"),
    ("After Customer 1, 12 leads came", "After Ann, 12 leads came"),
])
def test_a_list_of_customers_gets_every_name(text, shown):
    assert with_names(text, ["Ann", "Bo", "Cy"]) == shown


@pytest.mark.parametrize(("seconds", "text"), [
    (20, "less than a minute"), (3000, "50 min"), (7200, "2 h"), (200_000, "2 days"),
])
def test_span(seconds, text):
    assert span(seconds) == text


@pytest.mark.parametrize(("task", "days"), [
    ("Weekly report", 7), ("How was last month?", 30), ("The quarter in numbers", 90), ("Falcon's monthly numbers", 30),
])
def test_period(task, days):
    assert period(task) == days


def test_report_facts_are_labelled_numbers_without_names():
    facts = {f["label"]: f["value"] for f in report_facts(dashboard(7))}
    assert facts["New leads"] == "12 (Website 8, Facebook 4)"
    assert facts["Won"] == "3, worth GBP 12,500"
    assert facts["Time to first message"].startswith("4 min in the middle case")
    assert "Secret Name" not in str(facts)
    empty = dashboard(7)
    empty["outcomes"]["winRate"] = empty["speed"]["medianSeconds"] = None
    assert not {"Win rate", "Time to first message"} & {f["label"] for f in report_facts(empty)}


@pytest.mark.parametrize(("task", "agents"), [
    ("Who needs an answer first this morning?", ["triage"]),
    ("Write the weekly report", ["reporting"]),
    ("What is our refund policy?", ["research"]),
    ("Weekly report, and who is waiting in the inbox?", ["triage", "reporting"]),
    ("Tell me a joke", ["research"]),
])
def test_rules_choose_when_no_ai_can(task, agents):
    assert by_rules(task) == agents


def test_checked_holds_back_new_figures_and_links():
    assert checked(" 12 leads, 1100 pounds ", "12 leads; 1,100") == "12 leads, 1100 pounds"
    for text in ("13 leads", "see www.evil.example", "write to a@b.example", "  "):
        with pytest.raises(HeldBack):
            checked(text, "12 leads")


def test_a_choice_must_be_free():
    assert read_choice(choose("triage"), ["triage"])[0] == "triage"
    assert read_choice(choose("finish"), [])[0] == "finish"
    for bad in (choose("reporting"), "not json", "[1]", '{"next": 4}'):
        with pytest.raises(HeldBack):
            read_choice(bad, ["triage"])


def test_one_bad_next_step_does_not_cost_the_others():
    steps = [{"customer": 1, "next": "Offer 50% off"}, {"customer": 2, "next": "Call back"},
             {"customer": 9, "next": "Nobody"}, "nonsense"]
    summary, kept = read_triage(json.dumps({"summary": "Customer 1 first.", "steps": steps}), "Customer 1, 2", 2)
    assert summary == "Customer 1 first."
    assert kept == {2: "Call back"}


# ---- whole runs, against Postgres ----


def test_the_manager_hands_out_work_and_answers_from_the_results(kb, outside):
    outside.conversations = [conversation("Priya Shah", datetime.now(UTC) - timedelta(hours=3), needsHuman=True,
                                          humanReason="a complaint", lastPreview="Priya again: still no answer")]
    outside.replies = [
        choose("triage", "Who comes first?"),
        json.dumps({"summary": "Customer 1 comes first.", "steps": [{"customer": 1, "next": "Ring them today."}]}),
        choose("reporting", "Sum up the week."),
        "There were 12 new leads.",
        choose("finish"),
        "Answer Customer 1 first. The last 7 days brought 12 new leads and 3 wins.",  # 7 and 3: only in the numbers
    ]
    body = run(kb, "Who comes first, and how was the week? Mail me at boss@example.com")
    assert body["status"] == "Done"
    assert body["answer"] == "Answer Priya Shah first. The last 7 days brought 12 new leads and 3 wins."
    assert log_of(body) == [
        ("manager", "Asked the AI"), ("manager", "Decided"), ("triage", "Read"), ("triage", "Asked the AI"),
        ("manager", "Asked the AI"), ("manager", "Decided"), ("reporting", "Read"), ("reporting", "Asked the AI"),
        ("manager", "Asked the AI"), ("manager", "Decided"), ("manager", "Asked the AI"), ("manager", "Finished"),
        ("checker", "Asked the AI"), ("checker", "Passed"), ("reporting", "Asks first"),
    ]
    assert body["checked"] == "Passed"
    assert body["costUsd"] == pytest.approx(6 * 0.00055 + 0.0004)  # the checker's model has its own price
    inbox, week = body["results"]
    assert inbox["items"][0] | {"conversationId": ""} == {
        "conversationId": "", "name": "Priya Shah", "channel": "Email", "next": "Ring them today.",
        "why": "waiting 3 h, needs a person: a complaint",
    }
    assert week["facts"][1]["value"].startswith("12")
    assert not {"forAi", "check", "drafts"} & set(inbox)
    sent = b" ".join(r.content for r in outside.requests if "generativelanguage" in r.url.host)
    assert b"Priya" not in sent
    assert b"boss@" not in sent


def test_the_agents_only_read_until_someone_says_yes(kb, outside):
    outside.conversations = [conversation("Ann Lee", datetime.now(UTC))]
    outside.replies = [choose("triage"), "x", choose("reporting"), "x", choose("finish"), "x"]
    run(kb, "Everything please")
    crm = [r for r in outside.requests if r.url.host == "crm.test"]
    assert {r.method for r in crm} == {"GET"}
    assert all(r.headers["Authorization"].startswith("Bearer ") for r in crm)


def test_research_answers_from_the_documents(kb, outside):
    text = "## Selling\nOur sale fee is 1.2% plus VAT."
    kb.post("/api/agents/w/harbourline/documents", headers=headers(), json={"title": "Fees", "text": text})
    outside.replies = [
        choose("research", "What is the sale fee?"),
        json.dumps({"found": True, "answer": "The sale fee is 1.2% plus VAT.", "sources": [1]}),
        choose("finish"),
    ]
    body = run(kb, "What do we charge to sell a house?")
    assert body["answer"] == "The sale fee is 1.2% plus VAT."
    assert body["results"][0]["sources"][0]["title"] == "Fees"


def test_a_made_up_figure_is_held_back_and_the_facts_stay(kb, outside):
    outside.replies = [choose("reporting"), "There were 99 new leads.", choose("finish")]
    body = run(kb, "Weekly report")
    assert body["answer"] is None
    assert "99 isn't in the facts" in body["note"]
    assert ("reporting", "Held back") in log_of(body)
    assert body["results"][0]["facts"]


def test_the_manager_cannot_go_on_for_ever(kb, outside):
    outside.replies = [choose("research", "a fee?")] * 30
    body = run(kb, "Keep looking")
    assert body["status"] == "Done"
    assert sum(1 for s in body["steps"] if s["agent"] == "research") <= 4


def test_without_ai_the_rules_do_the_work(make_client, database, outside):
    outside.conversations = [conversation("Ann Lee", datetime.now(UTC) - timedelta(hours=2))]
    with make_client(database_url=database, ai_provider="") as client:
        body = run(client, "Weekly report, and who is waiting in the inbox?")
    assert body["status"] == "Done"
    assert [r["agent"] for r in body["results"]] == ["triage", "reporting"]
    assert "AI is off" in body["note"]
    assert body["checked"] is None
    assert body["results"][0]["text"] == "1 waiting. This is the order to answer them in:"
    assert body["results"][0]["items"][0]["why"] == "waiting 2 h"
    assert body["costUsd"] == 0


def test_nobody_waiting_says_why(kb, outside):
    outside.conversations = [conversation("Ann Lee", datetime.now(UTC), lastDirection="Out")]
    outside.replies = [choose("triage"), choose("finish")]
    body = run(kb, "Who is waiting?")
    assert body["answer"].startswith("Nobody is waiting for an answer. Open conversations: 1, and the team wrote last")


def test_a_busy_model_leaves_the_facts(kb, outside):
    outside.ai_status = 503
    body = run(kb, "Weekly report")
    assert body["status"] == "Done"
    assert "Gemini answered 503" in body["note"]
    assert body["results"][0]["facts"]


def test_when_the_crm_is_down_the_run_fails_and_says_so(kb, outside):
    outside.reads_status = 500
    outside.replies = [choose("reporting"), choose("finish")]
    body = run(kb, "Weekly report")
    assert body["status"] == "Failed"
    assert "The CRM service answered 500" in body["note"]


def test_an_unexpected_error_closes_the_run(kb, monkeypatch):
    monkeypatch.setattr("app.team.report_facts", lambda _: 1 / 0)
    body = run(kb, "Weekly report")
    assert (body["status"], body["note"]) == ("Failed", "Something went wrong in the agents service.")


def test_who_may_start_and_who_may_read(kb, outside):
    mine = run(kb, "Weekly report")
    outside.workspace_role = "Viewer"
    vera = token("Viewer", sub="u9", email="vera@growthdesk.test")
    assert kb.post(RUNS, headers=headers(vera), json={"task": "Weekly report"}).status_code == 403
    assert [r["id"] for r in kb.get(RUNS, headers=headers(vera)).json()] == [mine["id"]]
    outside.workspace_role = "Seat"
    seat = token("Agent", sub="u2", email="ben@growthdesk.test")
    assert kb.get(RUNS, headers=headers(seat)).json() == []
    assert kb.get(f"{RUNS}/{mine['id']}", headers=headers(seat)).status_code == 404
    own = run(kb, "Weekly report", seat)
    assert [r["id"] for r in kb.get(RUNS, headers=headers(seat)).json()] == [own["id"]]


def test_another_workspace_sees_nothing(kb, outside):
    mine = run(kb, "Weekly report")
    outside.workspaces["northpaw"] = "Northpaw Treats"
    other = "/api/agents/w/northpaw/runs"
    assert kb.get(other, headers=headers()).json() == []
    assert kb.get(f"{other}/{mine['id']}", headers=headers()).status_code == 404


def test_one_run_at_a_time_and_a_dead_one_does_not_block(kb, database):
    run(kb, "Weekly report")
    with psycopg.connect(database, autocommit=True) as conn:
        conn.execute("UPDATE agents.runs SET status = 'Running', started_at = now()")
        res = kb.post(RUNS, headers=headers(), json={"task": "Weekly report"})
        assert res.status_code == 409
        conn.execute("UPDATE agents.runs SET started_at = now() - interval '11 minutes'")
    assert kb.get(RUNS, headers=headers()).json()[0]["status"] == "Interrupted"
    assert run(kb, "Weekly report")["status"] == "Done"


def test_a_run_cut_off_by_a_restart_says_so(make_client, database, outside, monkeypatch):
    monkeypatch.setattr("app.llm.WAITS", (30, 30))  # the first AI call now takes long enough to be cut off
    outside.ai_status = 503
    with make_client(database_url=database) as client:
        run_id = client.post(RUNS, headers=headers(), json={"task": "Weekly report"}).json()["id"]
        time.sleep(0.2)
    with psycopg.connect(database) as conn:
        status, note = conn.execute("SELECT status, note FROM agents.runs WHERE id = %s", (run_id,)).fetchone()
    assert status == "Interrupted"
    assert "restarted" in note


@pytest.mark.parametrize("bad", [{"task": "Hi"}, {"task": "x" * 501}, {}, {"task": "zero \x00 byte"}])
def test_a_bad_task_is_a_400(kb, bad):
    assert kb.post(RUNS, headers=headers(), json=bad).status_code == 400
