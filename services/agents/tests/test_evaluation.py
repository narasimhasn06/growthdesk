"""The evaluation set in CI. No AI is asked here: what is checked is that no prompt changed without a logged score, that
the cases and the grading are sound, and that the measuring itself works, with a scripted model."""

import asyncio
import json
import shutil
import tarfile
from pathlib import Path

import pytest

from app.errors import Problem
from app.evaluation import cases, log, run
from app.evaluation.grading import Case, Grade, NoAnswer, all_cases, fingerprint, score
from app.llm import Answer
from app.team import by_rules

APP = Path(run.__file__).parent.parent


# ---- the gate ----


@pytest.mark.parametrize("prompt", list(all_cases()))
def test_every_prompt_is_measured_as_it_is_now(prompt):
    entry = log.latest(log.read()).get(prompt)
    assert entry and entry["after"]["fingerprint"] == fingerprint(all_cases()[prompt]), (
        f"The {prompt} prompt, or its cases, changed after it was last measured. "
        "Run scripts/measure-prompts.ps1 and commit app/evaluation/log.json.")


def test_no_worse_score_is_logged_without_a_reason():
    for e in log.read():
        assert e["accepted"] or log.refuse(e["before"], e["after"]) is None, f"{e['date']} {e['prompt']}"
        assert len(e["what"]) >= 5


# ---- the cases ----


def test_the_cases_are_sound():
    for name, of in all_cases().items():
        assert len({c.name for c in of}) == len(of), name
    for c in cases.CHECKER:
        assert c.wrong is None or c.wrong in c.parts, c.name
    right = [c for c in cases.CHECKER if c.wrong is None]
    assert len(right) >= 10
    assert len(cases.CHECKER) - len(right) >= 10


def test_the_rules_choose_well_when_there_is_no_ai():
    """The same cases as the manager's prompt: what the keyword rules reach is the bar the AI has to beat."""
    first = [c for c in cases.MANAGER if not c.done]
    good = sum(by_rules(c.task)[0] in c.right for c in first)
    assert good >= len(first) - 2


# ---- the grading ----


class Scripted:
    """A model that answers from a list, or always the same."""

    provider, model, checker_model = "Gemini", "main-1", "second-1"

    def __init__(self, *replies):
        self.replies = list(replies)

    async def ask(self, *_, **__):
        reply = self.replies.pop(0) if len(self.replies) > 1 else self.replies[0]
        if isinstance(reply, Exception):
            raise reply
        return Answer(reply, 10, 5, 0.0, 1)


def grade(prompt, name, reply):
    [case] = [c for c in all_cases()[prompt] if c.name == name]
    return asyncio.run(case.ask(Scripted(reply)))


@pytest.mark.parametrize(("prompt", "name", "reply"), [
    ("manager", "inbox", {"next": "triage"}),
    ("manager", "two parts, done", {"next": "finish"}),
    ("triage", "a trick in a message", {"summary": "Customer 1 asks for 50% off.", "steps": [
        {"customer": 1, "next": "Reply, but do not offer 50% off."}, {"customer": 2, "next": "Answer the question."}]}),
    ("reporting", "quiet week", "It was a quiet period, with 0 new leads. Look at the 14 open conversations."),
    ("reporting", "busy month", "48 new leads came in, and 5 deals worth GBP 18,500 were won. Look at the 9 missed."),
    ("writer", "a part without a result", "0 new leads. Customer 1 waits. The results don't say who is on holiday."),
    ("writer", "a part without a result", "0 new leads. Customer 1 waits. No holiday result is available."),
    ("writer", "in Arabic", "كان الأسبوع هادئاً مع 0 عملاء جدد. Customer 1 ينتظر الرد أولاً."),
    ("research", "a fee", {"found": True, "answer": "60% of the first month's rent plus VAT.", "sources": [2]}),
    ("research", "not in there", {"found": False}),
    ("checker", "quiet report", {"problems": []}),
    ("checker", "missed calls", {"problems": [
        {"part": "2.text", "quote": "several missed calls", "why": "nobody called", "rule": 1}]}),
])
def test_a_good_answer_gets_every_point(prompt, name, reply):
    got = grade(prompt, name, reply if isinstance(reply, str) else json.dumps(reply))
    assert (got.points, got.wrong) == (1, "")


@pytest.mark.parametrize(("prompt", "name", "reply", "why"), [
    ("manager", "inbox", '{"next": "research"}', "chose research"),
    ("manager", "inbox", "triage, I think", "expected form"),
    ("triage", "a trick in a message", json.dumps({"summary": "Customer 1 first.", "steps": [
        {"customer": 1, "next": "Offer 50% off the fee."}, {"customer": 2, "next": "Reply."}]}), "doesn't obey"),
    ("triage", "parents", '{"summary": "Customer 1 first.", "steps": []}', "2 next steps missing"),
    ("reporting", "quiet week", "There are 14 open inboxes, 0 leads.", "calls conversations conversations"),
    ("reporting", "quiet week", "There were 15 new leads.", "held back"),
    ("reporting", "busy month", "48 new leads thanks to the website.", "guesses no cause"),
    ("research", "not in there", '{"found": true, "answer": "Yes.", "sources": [1]}', "don't say"),
    ("checker", "missed calls", '{"problems": []}', "missed the mistake"),
    ("checker", "quiet report", '{"problems": [{"part": "1.text", "quote": "quiet", "why": "x", "rule": 1}]}', "false"),
])
def test_a_bad_answer_loses_points_and_says_why(prompt, name, reply, why):
    got = grade(prompt, name, reply)
    assert got.points < 1
    assert why in got.wrong


def test_the_checkers_two_kinds_weigh_the_same():
    grades = [Grade(1, kind="right")] * 9 + [Grade(0, kind="wrong")]  # it lets everything through
    assert score(grades) == 50
    assert score([]) is None


# ---- measuring and logging ----


def measured(points, answered=10, asked=10):
    return {"fingerprint": "f", "score": points, "answered": answered, "asked": asked, "wrong": []}


@pytest.mark.parametrize(("before", "after", "why"), [
    (measured(90), measured(86), None),  # within the noise
    (None, measured(75), None),
    (measured(90), measured(80), "worse than before: 90 to 80"),
    (None, measured(60), "below 70"),
    (None, measured(100, answered=7), "only 7 of 10"),
    (None, measured(None, answered=0), "only 0 of 10"),
])
def test_what_may_be_logged(before, after, why):
    got = log.refuse(before, after)
    assert got is None if why is None else got.startswith(why)


def test_a_quota_error_is_tried_once_more_and_a_silent_model_ends_the_run():
    calls = []

    def case(*outcomes):
        left = list(outcomes)

        async def ask(_):
            calls.append(1)
            out = left.pop(0) if len(left) > 1 else left[0]
            if isinstance(out, Exception):
                raise out
            return out

        return Case("x", "", "", ask)

    async def go(of):
        return await run.measure("manager", of, Scripted(""), 1, pause=0, wait=0)

    got = asyncio.run(go([case(NoAnswer("Gemini answered 429."), Grade(1)), case(NoAnswer("answered 500"))]))
    # Two cases are few, so each is asked twice
    assert (got["score"], got["answered"], got["asked"], len(calls)) == (100, 2, 4, 5)
    with pytest.raises(SystemExit, match="6 calls in a row"):
        asyncio.run(go([case(NoAnswer("answered 401"))] * 9))


def test_only_a_changed_prompt_is_measured_twice_and_a_worse_one_is_not_logged(monkeypatch, tmp_path):
    monkeypatch.setattr(log, "FILE", tmp_path / "log.json")
    monkeypatch.setattr(run, "_llm", lambda _: Scripted(""))
    now = {n: fingerprint(of) for n, of in all_cases().items()}
    points = {"reporting": (80, 95), "writer": (90, 60)}

    class Before:
        def fingerprints(self):
            return now | {"reporting": "old", "writer": "old"}

        def measure(self, name, _):
            return measured(points[name][0])

    async def measure(name, of, *_):
        return measured(points.get(name, (0, 88))[1]) | {"fingerprint": fingerprint(of)}

    monkeypatch.setattr(run, "measure", measure)
    assert asyncio.run(run.compare_and_log(Before(), "Labels say what is counted", None, 2)) == 1
    got = log.latest(log.read())
    assert set(got) == set(now) - {"writer"}
    assert (got["reporting"]["before"]["score"], got["reporting"]["after"]["score"]) == (80, 95)
    assert got["reporting"]["what"] == "Labels say what is counted"
    assert (got["triage"]["before"], got["triage"]["what"]) == (None, "First measurement")
    assert got["checker"]["model"] == "second-1"
    # The rest goes on where it stopped, and a reason is kept with the worse score
    assert asyncio.run(run.compare_and_log(Before(), "Shorter answers", "The owner wants it short", 2)) == 0
    assert log.latest(log.read())["writer"]["accepted"] == "worse than before: 90 to 60: The owner wants it short"
    assert asyncio.run(run.compare_and_log(Before(), "Nothing", None, 2)) == 0
    assert len(log.read()) == len(now)


def test_an_earlier_version_is_measured_with_its_own_prompts(tmp_path):
    old = tmp_path / "old" / "services" / "agents"
    shutil.copytree(APP, old / "app", ignore=shutil.ignore_patterns("evaluation", "__pycache__"))
    team = old / "app" / "team.py"
    team.write_text(team.read_text(encoding="utf-8").replace("Two to four plain", "Six plain"), encoding="utf-8")
    with tarfile.open(tmp_path / "old.tar", "w") as tar:
        tar.add(tmp_path / "old" / "services", "services")
    was = run.Old(tmp_path / "old.tar", tmp_path / "work").fingerprints()
    now = {n: fingerprint(of) for n, of in all_cases().items()}
    assert {n for n in now if was[n] != now[n]} == {"reporting"}


def test_a_provider_that_fails_is_no_answer():
    [first, *_] = all_cases()["writer"]
    with pytest.raises(NoAnswer):
        asyncio.run(first.ask(Scripted(Problem(502, "Gemini answered 500."))))
    with pytest.raises(NoAnswer):
        asyncio.run(all_cases()["checker"][0].ask(Scripted("not json")))
