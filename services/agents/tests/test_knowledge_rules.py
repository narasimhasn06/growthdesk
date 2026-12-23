"""The parts of the knowledge base that need no database: passages, masking, and what an answer must pass."""

import json
from uuid import uuid4

import psycopg
import pytest

from app.chunks import MAX_CHARS, Chunk, split
from app.db import why
from app.knowledge import SAMPLES, Passage, check_answer, figures, mask, merge
from app.llm import Answer

from .conftest import headers


def passage(n: int, text: str = "The fee is 1,100 pounds.", heading: str = "Fees") -> Passage:
    return Passage(n, uuid4(), "Guide", heading, text)


def answer(found=True, text="It is 1100.", sources=(1,)) -> Answer:
    return Answer(json.dumps({"found": found, "answer": text, "sources": sources}), 1, 1, 0, 1)


def test_passages_follow_the_headings():
    body = "# Guide\n\nHello.\n\n## Lettings\n\nOne.\nTwo.\n\nThree.\n\n### Deposits\nFour.\n\n## Sales ##\nFive."
    assert split("guide", body) == [
        Chunk("", "Hello."),
        Chunk("Lettings", "One.\nTwo.\n\nThree."),
        Chunk("Lettings > Deposits", "Four."),
        Chunk("Sales", "Five."),
    ]


def test_long_text_is_cut_at_sentences_and_nothing_is_lost():
    body = " ".join(f"Sentence number {i} is here." for i in range(200))
    chunks = split("t", body)
    assert len(chunks) > 5
    assert all(len(c.text) <= MAX_CHARS and c.text.endswith("here.") for c in chunks)
    assert " ".join(c.text for c in chunks) == body


def test_text_without_spaces_or_stops_is_still_cut():
    chunks = split("t", "x" * 2500)
    assert [len(c.text) for c in chunks] == [900, 900, 700]


def test_headings_alone_give_no_passages():
    assert split("t", "# One\n\n## Two\n") == []


def test_every_sample_has_a_title_and_short_passages():
    files = list(SAMPLES.glob("*/*.md"))
    assert len(files) == 9
    for f in files:
        text = f.read_text(encoding="utf-8")
        assert text.startswith("# ")
        assert 3 <= len(split(text.splitlines()[0][2:], text)) <= 8


def test_masking_keeps_dates_and_prices():
    text = "I'm sam@example.com, +44 7700 900123. Is 2026-12-23 fine, for 1,100?"
    assert mask(text) == "I'm [email], [number]. Is 2026-12-23 fine, for 1,100?"


def test_a_passage_found_by_both_searches_comes_first():
    a, b, c = passage(1), passage(2), passage(3)
    assert [p.chunk_id for p in merge([a, b], [c, b])] == [2, 1, 3]


@pytest.mark.parametrize(("text", "expected"), [
    ("1,100 and 1100", {"1100"}), ("09:00", {"9", "0"}), ("1.2% or 1.50", {"1.2", "1.5"}),
    ("\u0661\u066c\u0661\u0660\u0660", {"1100"}), ("12.", {"12"}), ("1,499, 56", {"1499", "56"}), ("none", set()),
])
def test_figures(text, expected):
    assert figures(text) == expected


def test_a_good_answer_shows_only_the_passages_it_names():
    p = [passage(1), passage(2)]
    result = check_answer(answer(sources=[2, 2]), "How much?", p)
    assert result["answer"] == "It is 1100."
    assert [s["documentId"] for s in result["sources"]] == [str(p[1].document_id)]


@pytest.mark.parametrize(("reply", "why"), [
    (answer(text="It is 990."), "990"),
    (answer(sources=[]), "name its passages"),
    (answer(sources=[3]), "name its passages"),
    (answer(sources=[True]), "name its passages"),
    (answer(text=""), "name its passages"),
    (Answer("Sure! It is 1100.", 1, 1, 0, 1), "expected form"),
    (Answer("[]", 1, 1, 0, 1), "expected form"),
])
def test_an_answer_that_cannot_be_traced_is_held_back(reply, why):
    result = check_answer(reply, "How much?", [passage(1)])
    assert "answer" not in result
    assert why in result["note"]
    assert len(result["sources"]) == 1


def test_a_figure_from_the_question_may_be_repeated():
    assert check_answer(answer(text="For 3 people it is 1,100."), "And for 3 people?", [passage(1)])["answer"]


def test_not_found_is_said_plainly():
    assert check_answer(answer(found=False, text="", sources=[]), "q", [passage(1)]) == {
        "note": "The documents don't answer this."
    }


@pytest.mark.parametrize("value", [
    "Host=db.example;Database=growthdesk;Username=u;Password=hunter2;SSL Mode=Require",  # the .NET form
    "psql 'postgresql://u:hunter2@db.example/growthdesk'",
    '"postgresql://u:hunter2@db.example/growthdesk"',
])
def test_a_connection_string_in_the_wrong_form_is_named_without_showing_it(make_client, caplog, value):
    res = make_client(database_url=value).get("/api/agents/w/harbourline/documents", headers=headers())
    assert res.status_code == 503
    assert "must start with postgresql://" in res.json()["detail"]
    assert "hunter2" not in res.text + caplog.text


@pytest.mark.parametrize(("driver_says", "page_says"), [
    ('FATAL: password authentication failed for user "u"', "user name or password"),
    ("failed to resolve host 'db.example'", "host name"),
    ('FATAL: database "x" does not exist', "doesn't exist"),
    ("connection timeout expired", "didn't answer"),
])
def test_why_the_database_was_not_reached(driver_says, page_says):
    assert page_says in why(psycopg.OperationalError(driver_says))
