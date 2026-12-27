"""The log of prompt changes (log.json): what changed, and the score before and after.

The newest entry of each prompt must carry the fingerprint of the prompt as it is now. tests/test_evaluation.py checks
that, so CI refuses a prompt that was changed and not measured.
"""

import json
from pathlib import Path

FILE = Path(__file__).parent / "log.json"
NOISE = 5  # points: the same prompt can score this much more or less from one run to the next
ENOUGH = 0.8  # of the cases must have an answer, or the score says little
LOWEST = 70  # below this a prompt isn't good enough, unless someone wrote down why it is accepted


def read() -> list[dict]:
    return json.loads(FILE.read_text(encoding="utf-8")) if FILE.exists() else []


def latest(entries: list[dict]) -> dict[str, dict]:
    """The newest entry of each prompt."""
    return {e["prompt"]: e for e in entries}


def refuse(before: dict | None, after: dict) -> str | None:
    """Why this result may not be logged without a reason. `before` and `after` are measurements (run.py)."""
    if after["score"] is None or after["answered"] < ENOUGH * after["asked"]:
        return f"only {after['answered']} of {after['asked']} calls got an answer; measure again later"
    if before and before["score"] is not None and after["score"] < before["score"] - NOISE:
        return f"worse than before: {before['score']} to {after['score']}"
    if after["score"] < LOWEST:
        return f"below {LOWEST}"
    return None


def add(entry: dict) -> None:
    text = json.dumps([*read(), entry], ensure_ascii=False, indent=2)
    FILE.write_text(text + "\n", encoding="utf-8", newline="\n")
