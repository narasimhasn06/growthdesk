"""Measures the agents' prompts with the real model. Run it through scripts/measure-prompts.ps1.

    python -m app.evaluation.run --old /old.tar --what "Why the prompt changed"
        measures every prompt that differs from the log, first as it was in that archive and then as it is now, and
        writes both scores to log.json
    python -m app.evaluation.run --compare
        measures all prompts as they are and compares them with the log; for the weekly check in GitHub Actions

It uses the service's own settings and key, and no customer data. A prompt that is done is logged at once, so after a
used-up quota the next run goes on with the rest.
"""

import argparse
import asyncio
import json
import logging
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
from datetime import UTC, datetime
from pathlib import Path

import httpx

from ..config import Settings
from ..llm import Llm
from . import log
from .grading import Case, NoAnswer, all_cases, fingerprint, score

HERE = Path(__file__).parent
ROUNDS = 2
PAUSE = 2  # seconds between calls, for the provider's limit per minute
SLOWER = {"checker": 5}  # its model has a lower limit; past it the main model checks, and that is another measurement
WAIT = 30  # seconds after "429", then once more
GIVE_UP = 6  # calls in a row without an answer: the quota for today is used up, or the key is wrong
WORSE = 10  # points below the log at which the weekly check fails


def say(text: str) -> None:
    print(text, file=sys.stderr, flush=True)  # stdout is for the numbers


def times(of: list[Case], rounds: int) -> int:
    """A prompt with few cases is asked twice as often: with 6 answers one slip costs up to 17 points."""
    return rounds * (2 if len(of) < 6 else 1)


async def measure(
    name: str, of: list[Case], llm: Llm, rounds: int, pause: float | None = None, wait: float = WAIT
) -> dict:
    """{"fingerprint", "score", "answered", "asked", "wrong": [...], "byMain"}"""
    pause = SLOWER.get(name, PAUSE) if pause is None else pause
    grades, wrong, silent = [], [], 0
    for _ in range(times(of, rounds)):
        for case in of:
            grade = None
            for again in (True, False):
                try:
                    grade = await case.ask(llm)
                    break
                except NoAnswer as e:
                    if not (again and "429" in str(e)):
                        say(f"   {name}, {case.name}: no answer ({e})")
                        break
                    await asyncio.sleep(wait)
            silent = 0 if grade else silent + 1
            if silent >= GIVE_UP:
                raise SystemExit(f"Stopped at {name}: {GIVE_UP} calls in a row got no answer. What is done is logged.")
            if grade:
                grades.append(grade)
                if grade.points < 1:
                    wrong.append(f"{case.name}: {grade.wrong}")
            await asyncio.sleep(pause)
    return {"fingerprint": fingerprint(of), "score": score(grades), "answered": len(grades),
            "asked": times(of, rounds) * len(of), "wrong": list(dict.fromkeys(wrong)),
            "byMain": sum(g.by == llm.model for g in grades)}


def _llm(http: httpx.AsyncClient) -> Llm:
    llm = Llm(http, Settings(ai_calls_per_hour=100_000))  # the cap is there for the service, not for this
    if not llm.provider:
        raise SystemExit("AI is off: set AI_PROVIDER and its key in .env first.")
    return llm


async def _here(names: list[str], rounds: int) -> dict[str, dict]:
    """Measures these prompts of the code this file stands in."""
    async with httpx.AsyncClient() as http:
        llm = _llm(http)
        return {n: await measure(n, all_cases()[n], llm, rounds) for n in names}


class Old:
    """The code of an earlier commit, with today's cases: its prompts are measured in a process of their own."""

    def __init__(self, archive: Path, folder: Path):
        with tarfile.open(archive) as tar:
            tar.extractall(folder, filter="data")
        self._root = next(folder.rglob("app/team.py")).parent.parent
        shutil.copytree(HERE, self._root / "app" / "evaluation", dirs_exist_ok=True)

    def _run(self, *args: str) -> dict:
        done = subprocess.run(  # noqa: S603
            [sys.executable, "-m", "app.evaluation.run", *args], cwd=self._root, stdout=subprocess.PIPE,
            env=os.environ | {"PYTHONPATH": str(self._root)}, check=False)
        if done.returncode:
            raise SystemExit("The earlier prompts couldn't be measured; the lines above say why.")
        return json.loads(done.stdout)

    def fingerprints(self) -> dict[str, str]:
        return self._run("--list")

    def measure(self, name: str, rounds: int) -> dict:
        return self._run("--json", name, "--rounds", str(rounds))[name]


def shown(m: dict | None) -> str:
    if m is None:
        return "not measured"
    main = f", {m['byMain']} by the main model" if m.get("byMain") else ""
    return f"{m['score']} ({m['answered']} of {m['asked']} answered{main})"


async def compare_and_log(old: Old | None, what: str, accept: str | None, rounds: int) -> int:
    now, logged = all_cases(), log.latest(log.read())
    todo = [n for n, of in now.items() if logged.get(n, {}).get("after", {}).get("fingerprint") != fingerprint(of)]
    if not todo:
        say("Every prompt is as it was last measured: nothing to do.")
        return 0
    earlier = old.fingerprints() if old else {}
    changed = {n for n in todo if n in earlier and earlier[n] != fingerprint(now[n])}
    calls = {n: times(now[n], rounds) * len(now[n]) * (2 if n in changed else 1) for n in todo}
    minutes = sum(c * (SLOWER.get(n, PAUSE) + 2.5) for n, c in calls.items()) / 60
    say(f"To measure: {', '.join(todo)}. About {sum(calls.values())} AI calls, {max(1, round(minutes))} minutes.")
    refused = 0
    async with httpx.AsyncClient() as http:
        llm = _llm(http)
        for name in todo:
            before = await asyncio.to_thread(old.measure, name, rounds) if name in changed else None
            after = await measure(name, now[name], llm, rounds)
            say(f"{name}: before {shown(before)}, now {shown(after)}")
            for when, m in (("before", before), ("now", after)):
                for line in m["wrong"] if m else []:
                    say(f"      {when}: {line}")
            why = log.refuse(before, after)
            if why and (not accept or after["score"] is None):
                refused += 1
                say(f"   NOT LOGGED: {why}.")
                continue
            log.add({
                "date": f"{datetime.now(UTC):%Y-%m-%d}", "prompt": name,
                # As in that commit, but not as in the log: then it was the cases that changed
                "what": what if name in changed else "Cases corrected, prompt as it was" if name in logged
                else "First measurement",
                "model": llm.checker_model if name == "checker" else llm.model, "rounds": rounds,
                "before": before, "after": after, "accepted": f"{why}: {accept}" if why else None,
            })
    say("Done." if not refused else f"{refused} not logged. Improve the prompt, or say why it is fine with -Accept.")
    return 1 if refused else 0


async def compare(rounds: int) -> int:
    logged, bad = log.latest(log.read()), 0
    for name, m in (await _here(list(all_cases()), rounds)).items():
        was = logged[name]["after"]["score"] if name in logged else None
        few = m["score"] is None or m["answered"] < log.ENOUGH * m["asked"]
        worse = not few and was is not None and m["score"] < was - WORSE
        bad += worse
        verdict = "too few answers to tell" if few else "WORSE" if worse else "ok"
        say(f"{name}: {shown(m)}, in the log {was}: {verdict}")
        for line in m["wrong"]:
            say(f"      {line}")
    return 1 if bad else 0


def main() -> int:
    logging.basicConfig(level=logging.ERROR)  # a busy or used-up model is counted, not told line by line
    p = argparse.ArgumentParser(prog="app.evaluation.run")
    p.add_argument("--old", type=Path)
    p.add_argument("--what", default="")
    p.add_argument("--accept")
    p.add_argument("--rounds", type=int, default=ROUNDS)
    p.add_argument("--compare", action="store_true")
    p.add_argument("--list", action="store_true")
    p.add_argument("--json", nargs="+")
    a = p.parse_args()
    if a.list:
        print(json.dumps({n: fingerprint(of) for n, of in all_cases().items()}))
        return 0
    if a.json:
        print(json.dumps(asyncio.run(_here(a.json, a.rounds))))
        return 0
    if a.compare:
        return asyncio.run(compare(a.rounds))
    if len(a.what.strip()) < 5:
        p.error("say in --what why the prompts changed")
    with tempfile.TemporaryDirectory() as folder:
        old = Old(a.old, Path(folder)) if a.old else None
        return asyncio.run(compare_and_log(old, a.what.strip(), a.accept, a.rounds))


if __name__ == "__main__":
    sys.exit(main())
