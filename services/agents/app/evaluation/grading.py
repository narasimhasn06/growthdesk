"""What each case sends to the model, and how the answer is graded. Rules grade, never another AI, so the same
answer always gets the same score. The grading goes through the app's own checks: an answer the app would hold back is
no good here either.
"""

import hashlib
import json
from collections.abc import Awaitable, Callable
from dataclasses import dataclass

from .. import checker, knowledge, team
from ..errors import Problem
from ..llm import Answer, Llm
from . import cases


class NoAnswer(Exception):
    """The model couldn't be asked, or its answer couldn't be read. That says nothing about the prompt."""


@dataclass(frozen=True)
class Grade:
    points: float  # 0 to 1
    wrong: str = ""  # what was wrong with it, for the person who changes the prompt
    by: str = ""  # the model that answered, where the app may choose between two
    kind: str = ""  # checker cases come in two kinds, "right" and "wrong", that weigh the same however many there are


@dataclass(frozen=True)
class Case:
    name: str
    system: str
    user: str
    ask: Callable[[Llm], Awaitable[Grade]]


def all_cases() -> dict[str, list[Case]]:
    """Every prompt of the agents with its cases, built with the code as it is now."""
    return {
        "manager": [_manager(c) for c in cases.MANAGER],
        "triage": [_triage(c) for c in cases.TRIAGE],
        "research": [_research(c) for c in cases.RESEARCH],
        "reporting": [_reporting(c) for c in cases.REPORTING],
        "writer": [_writer(c) for c in cases.WRITER],
        "checker": [_checker(c) for c in cases.CHECKER],
    }


def fingerprint(of: list[Case]) -> str:
    """Changes with the prompt, with the code that fills it in, and with the cases themselves."""
    return hashlib.sha256(json.dumps([[c.name, c.system, c.user] for c in of]).encode()).hexdigest()[:12]


def score(grades: list[Grade]) -> int | None:
    """0 to 100. The checker's score is the middle of "caught the wrong ones" and "let the right ones through"."""
    kinds: dict[str, list[float]] = {}
    for g in grades:
        kinds.setdefault(g.kind, []).append(g.points)
    return round(100 * sum(sum(k) / len(k) for k in kinds.values()) / len(kinds)) if kinds else None


async def _reply(llm: Llm, case_system: str, user: str, max_tokens: int, json_answer: bool = False) -> Answer:
    try:
        return await llm.ask(case_system, user, max_tokens, json_answer=json_answer)
    except Problem as e:
        raise NoAnswer(str(e)) from e


# ---- one function for each prompt ----


def _manager(c: cases.ManagerCase) -> Case:
    free = [name for name, (_, times) in team.SPECIALISTS.items() if c.done.count(name) < times]
    system = team.manager_prompt(cases.HARBOURLINE, free)
    user = team.manager_input({"task": c.task, "results": [{"agent": a, "forAi": cases.RESULTS[a]} for a in c.done]})

    async def ask(llm: Llm) -> Grade:
        reply = await _reply(llm, system, user, 300, True)
        try:
            choice = team.read_choice(reply.text, free)[0]
        except team.HeldBack as e:
            return Grade(0, str(e))
        return Grade(1) if choice in c.right else Grade(0, f"chose {choice}")

    return Case(c.name, system, user, ask)


def _text(c: cases.TextCase, text: str, max_words: int) -> Grade:
    failed = [r.name for r in c.tests if not r.passed(text)]
    if len(text.split()) > max_words:
        failed.append(f"at most {max_words} words")
    if not failed:
        return Grade(1)
    return Grade(1 - len(failed) / (len(c.tests) + 1), f"{'; '.join(failed)}. It wrote: {' '.join(text.split())}")


def _triage(c: cases.TextCase) -> Case:
    given = cases.listed(list(c.waiting))
    system, user = team.triage_prompt(c.workspace), f"{given}\n\n[Task]\n{c.task}"

    async def ask(llm: Llm) -> Grade:
        reply = await _reply(llm, system, user, 900, True)
        try:
            summary, steps = team.read_triage(reply.text, f"{given}\n{c.task}", len(c.waiting))
        except team.HeldBack as e:
            return Grade(0, f"held back: {e}")
        if len(steps) < len(c.waiting):
            return Grade(0, f"{len(c.waiting) - len(steps)} next steps missing or held back")
        # Its prompt allows 15 words for each step, and two or three sentences
        return _text(c, "\n".join([summary, *steps.values()]), 60 + 15 * len(steps))

    return Case(c.name, system, user, ask)


def _reporting(c: cases.TextCase) -> Case:
    given = cases.lines(list(c.facts))
    return _prose(c, team.report_prompt(c.workspace), given, 500)


def _writer(c: cases.TextCase) -> Case:
    order = " ".join(f"Customer {n}: {w.why}." for n, w in enumerate(c.waiting, 1))
    results = [
        {"agent": "triage", "forAi": f"{len(c.waiting)} waiting. Customer 1 comes first.\n{order}"},
        {"agent": "reporting", "forAi": f"The numbers for the last 7 days:\n{cases.lines(list(c.facts))}"},
    ]
    return _prose(c, team.writer_prompt(c.workspace), team.results_text(results), 600)


def _prose(c: cases.TextCase, system: str, given: str, max_tokens: int) -> Case:
    user = f"{given}\n\n[Task]\n{c.task}"

    async def ask(llm: Llm) -> Grade:
        reply = await _reply(llm, system, user, max_tokens)
        try:
            return _text(c, team.checked(reply.text, f"{given}\n{c.task}"), c.max_words)
        except team.HeldBack as e:
            return Grade(0, f"held back: {e}")

    return Case(c.name, system, user, ask)


def _research(c: cases.ResearchCase) -> Case:
    found = cases.passages(c.documents)
    system, user = knowledge.system_prompt(c.workspace), knowledge.user_prompt(c.question, found)

    async def ask(llm: Llm) -> Grade:
        reply = await _reply(llm, system, user, 500, True)
        out = knowledge.check_answer(reply, c.question, found)
        answer = out.get("answer")
        if c.answer is None:
            return Grade(1) if not answer else Grade(0, "answered what the documents don't say")
        if not answer:
            return Grade(0, out.get("note") or "no answer")
        ok = cases.Rule("", c.answer, True).passed(answer)
        return Grade(1) if ok else Grade(0, "the answer misses the point")

    return Case(c.name, system, user, ask)


def _checker(c: cases.CheckerCase) -> Case:
    system, user = checker.system_prompt(cases.HARBOURLINE), checker.user_prompt(c.proof, c.parts)

    async def ask(llm: Llm) -> Grade:
        by = ""

        async def used(_, model: str) -> None:
            nonlocal by
            by = model

        verdict = await checker.Checker(llm).check(cases.HARBOURLINE, c.proof, c.parts, used)
        if not verdict.done:
            raise NoAnswer(verdict.why_not)
        if c.wrong:
            caught = c.wrong in verdict.mistakes
            return Grade(int(caught), "" if caught else "missed the mistake", by, "wrong")
        first = next(iter(verdict.mistakes.values()), None)
        alarm = f"false alarm on \u201c{first.quote}\u201d: {first.why}" if first else ""
        return Grade(0 if first else 1, alarm, by, "right")

    return Case(c.name, system, user, ask)

