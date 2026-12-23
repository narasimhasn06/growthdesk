"""What the two agents that read the CRM work with: the inbox list for triage, the dashboard's numbers for reporting.

Plain functions, no AI and no network, so each rule can be tested by itself. The order of the inbox and every number
come from here; the model only puts words to them. That way a wrong answer from the model can't hide an urgent customer.
"""

import re
from dataclasses import dataclass
from datetime import UTC, datetime

from .knowledge import mask

TOP = 10  # conversations handed to the model and shown
LINK = re.compile(r"(?:https?://|www\.)\S+", re.IGNORECASE)
EMAIL_OR_LINK = re.compile(r"https?://|www\.|\S+@\S+\.\S+", re.IGNORECASE)


# ---- inbox triage ----


@dataclass(frozen=True)
class Waiting:
    conversation_id: str
    name: str
    channel: str
    why: str  # why it stands where it stands
    next: str  # what to do, by rule; the model may word it better
    prompt: str  # what the model is told: no name, email, phone number or link


def triage(rows: list[dict], now: datetime) -> list[Waiting]:
    """The open conversations where the customer wrote last. First those that need a person, then the urgent ones,
    then whoever has waited longest."""

    def waited(row: dict) -> float:
        return max(0, (now - _time(row["lastMessageAt"])).total_seconds())

    def rank(row: dict) -> tuple:
        urgent = "High" in (row["urgency"], row["aiUrgency"])
        return (not row["needsHuman"], not urgent, -waited(row))

    waiting = [r for r in rows if r["lastDirection"] == "In" and not r["optedOut"] and r["status"] == "Open"]
    return [_waiting(n, r, span(waited(r))) for n, r in enumerate(sorted(waiting, key=rank)[:TOP], start=1)]


def _waiting(n: int, r: dict, waited: str) -> Waiting:
    why = [f"waiting {waited}"]
    if r["needsHuman"]:
        why.append(f"needs a person: {(r['humanReason'] or 'flagged').rstrip('. ')}")
    if "High" in (r["urgency"], r["aiUrgency"]):
        why.append("urgent")
    if r["aiCategory"] and r["aiCategory"].lower() not in " ".join(why).lower():
        why.append(r["aiCategory"].lower())
    if r["aiMood"] in ("Angry", "Negative"):
        why.append(f"mood {r['aiMood'].lower()}")
    if r["temperature"] == "Hot":
        why.append("hot lead")
    if r["needsHuman"]:
        step = "Answer this one yourself."
    elif r["hasDraft"]:
        step = "Check the suggested reply and send it."
    else:
        step = "Write a reply."
    reasons = ", ".join(why)
    # "Customer 3" stands in for the name; the name is put back when the answer is shown
    facts = without_name(f"{reasons}; suggested reply ready: {'yes' if r['hasDraft'] else 'no'}", r["contactName"])
    message = without_name(r["lastPreview"], r["contactName"])
    prompt = f"[Customer {n}] by {r['lastChannel']}; {facts}\n<message>{message}</message>"
    return Waiting(r["id"], r["contactName"] or "Unnamed contact", r["lastChannel"], reasons, step, prompt)


def without_name(text: str, name: str) -> str:
    text = LINK.sub("[link]", mask(text))
    for part in sorted({p for p in name.split() if len(p) >= 3}, key=len, reverse=True):
        text = re.sub(rf"(?<!\w){re.escape(part)}(?!\w)", "[name]", text, flags=re.IGNORECASE)
    return text


def with_names(text: str, names: list[str]) -> str:
    """ "Customer 2" back to the real name, for the team's own screen."""

    def name(m: re.Match) -> str:
        n = int(m[1])
        return names[n - 1] if 1 <= n <= len(names) else m[0]

    return re.sub(r"\[?\bCustomer (\d{1,2})\b\]?", name, text)


def span(seconds: float) -> str:
    if seconds < 60:
        return "less than a minute"
    minutes = round(seconds / 60)
    if minutes < 60:
        return f"{minutes} min"
    if minutes < 48 * 60:
        return f"{round(minutes / 60)} h"
    return f"{round(minutes / 1440)} days"


def _time(iso: str) -> datetime:
    at = datetime.fromisoformat(iso)
    return at if at.tzinfo else at.replace(tzinfo=UTC)


# ---- reporting ----


def period(task: str) -> int:
    """The dashboard has 7, 30 and 90 days; a week unless the task says otherwise."""
    if re.search(r"\b(quarter|90 days|three months|3 months)\b", task, re.IGNORECASE):
        return 90
    if re.search(r"\b(month|monthly|30 days)\b", task, re.IGNORECASE):
        return 30
    return 7


def report_facts(d: dict) -> list[dict]:
    """The dashboard as labelled numbers. Counts only: no customer is named."""
    leads, won, speed, inbox = d["leads"], d["outcomes"], d["speed"], d["inbox"]
    calls, bookings = d["calls"], d["bookings"]
    sources = ", ".join(f"{s['label']} {s['count']}" for s in leads["bySource"][:5])
    facts = [
        ("Period", f"last {d['days']} days"),
        ("New leads", f"{leads['new']}{f' ({sources})' if sources else ''}"),
        ("Open leads", f"{leads['hot']} hot, {leads['warm']} warm, {leads['cool']} cool"),
        ("Won", f"{won['won']}, worth {d['currency']} {won['wonValue']:,.0f}"),
        ("Lost", str(won["lost"])),
    ]
    if won["winRate"] is not None:
        facts.append(("Win rate", f"{won['winRate']}%"))
    if speed["medianSeconds"] is not None:
        answered = f"{speed['measured']} of {speed['leads']} new leads got a first message"
        facts.append(("Time to first message", f"{span(speed['medianSeconds'])} in the middle case; {answered}"))
    facts += [
        ("Messages", f"{inbox['inbound']} in, {inbox['outbound']} out"),
        ("Inbox now", f"{inbox['open']} open, {inbox['unread']} unread, {inbox['needsHuman']} need a person"),
        ("Replies waiting for approval", str(inbox["pendingDrafts"])),
        ("Calls", f"{calls['answered']} answered, {calls['missed']} missed, {calls['textedBack']} texted back"),
        ("Bookings", f"{bookings['made']} made, {bookings['cancelled']} cancelled"),
        ("Bookings to come", str(bookings["upcoming"])),
    ]
    return [{"label": label, "value": value} for label, value in facts]
