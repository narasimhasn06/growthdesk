"""The knowledge base against a real Postgres with pgvector (skipped when AGENTS_TEST_DB is not set)."""

import json

import psycopg
import pytest

from .conftest import headers

W = "/api/agents/w/harbourline"
DOC = {"title": "House rules", "text": "## Selling\nOur sale fee is 1.2% plus VAT.\n\n## Animals\nPets are welcome."}


def post(client, path, body=None, workspace="harbourline"):
    return client.post(f"/api/agents/w/{workspace}{path}", headers=headers(), json=body)


def titles(client, workspace="harbourline"):
    return [d["title"] for d in client.get(f"/api/agents/w/{workspace}/documents", headers=headers()).json()]


def model_says(outside, answer, sources, found=True):
    text = json.dumps({"found": found, "answer": answer, "sources": sources})
    outside.gemini_parts = [{"text": text}]


def test_without_a_database_the_rest_still_works(client):
    status = client.get(f"{W}/status", headers=headers())
    assert status.json()["knowledge"] is False
    assert client.get(f"{W}/documents", headers=headers()).status_code == 503


def test_an_unreachable_database_is_a_clear_503(make_client, monkeypatch):
    monkeypatch.setattr("app.db.AsyncConnectionPool.connection", _refuse)
    with make_client(database_url="host=127.0.0.1 port=1 dbname=x") as client:
        res = client.get(f"{W}/documents", headers=headers())
    assert res.status_code == 503
    assert "didn't answer" in res.json()["detail"]


def _refuse(*_, **__):
    raise psycopg.OperationalError("refused")


def test_add_list_read_delete(kb):
    assert post(kb, "/documents", DOC).json() == {"added": 1, "note": None}
    [row] = kb.get(f"{W}/documents", headers=headers()).json()
    assert (row["title"], row["passages"], row["byMeaning"]) == ("House rules", 2, True)
    assert row["addedBy"] == "ava@growthdesk.test"
    one = f"{W}/documents/{row['id']}"
    assert kb.get(one, headers=headers()).json()["body"] == DOC["text"]
    assert kb.delete(one, headers=headers()).status_code == 204
    assert kb.get(one, headers=headers()).status_code == 404
    assert kb.delete(one, headers=headers()).status_code == 404
    assert titles(kb) == []


def test_the_same_title_is_refused_before_paying_for_embeddings(kb, outside):
    post(kb, "/documents", DOC)
    before = len(outside.requests)
    res = post(kb, "/documents", DOC | {"title": "HOUSE  rules"})
    assert res.status_code == 409
    assert all(r.url.host == "crm.test" for r in outside.requests[before:])


@pytest.mark.parametrize("bad", [
    DOC | {"title": "x"}, DOC | {"text": "short"}, DOC | {"text": "# A\n## B\n### Only headings here"},
    DOC | {"text": "a" * 60_001}, {"title": "No text"},
])
def test_a_bad_document_is_a_400(kb, bad):
    assert post(kb, "/documents", bad).status_code == 400


def test_a_zero_byte_does_no_harm(kb):
    assert post(kb, "/documents", DOC | {"text": DOC["text"] + "\x00"}).status_code == 201
    assert post(kb, "/ask", {"question": "sale\x00 fee"}).status_code == 200


def test_one_workspace_never_sees_anothers_documents(kb, outside):
    outside.workspaces["northpaw"] = "Northpaw Treats"
    post(kb, "/documents", DOC)
    document_id = kb.get(f"{W}/documents", headers=headers()).json()[0]["id"]
    other = f"/api/agents/w/northpaw/documents/{document_id}"
    assert titles(kb, "northpaw") == []
    assert kb.get(other, headers=headers()).status_code == 404
    assert kb.delete(other, headers=headers()).status_code == 404
    asked = post(kb, "/ask", {"question": "What is the sale fee?"}, "northpaw").json()
    assert (asked["note"], asked["sources"]) == ("No document mentions this.", [])
    assert titles(kb) == ["House rules"]


def test_roles(kb, outside):
    post(kb, "/documents", DOC)
    outside.workspace_role = "Seat"
    assert post(kb, "/documents/samples").status_code == 403
    assert post(kb, "/ask", {"question": "What is the sale fee?"}).status_code == 200
    outside.workspace_role = "Viewer"
    spent = len([r for r in outside.requests if r.url.host != "crm.test"])
    assert titles(kb) == ["House rules"]
    assert post(kb, "/ask", {"question": "What is the sale fee?"}).status_code == 403
    assert post(kb, "/documents", DOC).status_code == 403
    assert post(kb, "/documents/index").status_code == 403
    assert len([r for r in outside.requests if r.url.host != "crm.test"]) == spent


def test_an_answer_names_its_passage(kb, outside):
    post(kb, "/documents", DOC)
    model_says(outside, "The sale fee is 1.2% plus VAT.", [1])
    body = post(kb, "/ask", {"question": "What do you charge to sell my home? I'm on 07700 900123"}).json()
    assert body["answer"] == "The sale fee is 1.2% plus VAT."
    assert [(s["title"], s["heading"]) for s in body["sources"]] == [("House rules", "Selling")]
    assert body["search"] == "meaning and words"
    assert body["costUsd"] > 0
    sent = [r.content.decode() for r in outside.requests if r.url.host != "crm.test"]
    assert not any("900123" in s for s in sent)  # the phone number stays here


def test_search_by_meaning_finds_what_words_cannot(kb):
    post(kb, "/documents", DOC)
    body = post(kb, "/ask", {"question": "Could my cat live there?"}).json()  # the text says "Pets"
    assert body["sources"][0]["heading"] == "Animals"


def test_a_made_up_figure_is_held_back(kb, outside):
    post(kb, "/documents", DOC)
    model_says(outside, "The sale fee is 2% plus VAT.", [1])
    body = post(kb, "/ask", {"question": "What is the sale fee?"}).json()
    assert body["answer"] is None
    assert "held back" in body["note"]
    assert body["sources"]


def test_with_ai_off_words_still_find_the_passage(make_client, database, outside):
    with make_client(database_url=database, gemini_api_key="") as client:
        post(client, "/documents", DOC)
        body = post(client, "/ask", {"question": "How big are your fees for selling?"}).json()
        assert body["search"] == "words"
        assert body["sources"][0]["heading"] == "Selling"
        assert client.get(f"{W}/documents", headers=headers()).json()[0]["byMeaning"] is False
        assert post(client, "/documents/index").status_code == 409
    assert all(r.url.host == "crm.test" for r in outside.requests)


def test_a_document_saved_while_gemini_is_down_can_be_indexed_later(kb, outside):
    outside.embeddings_status = 503
    assert "words only" in post(kb, "/documents", DOC).json()["note"]
    assert post(kb, "/ask", {"question": "What is the sale fee?"}).json()["search"] == "words"
    assert post(kb, "/documents/index").status_code == 502
    outside.embeddings_status = 200
    assert post(kb, "/documents/index").json() == {"indexed": 1}
    assert post(kb, "/documents/index").json() == {"indexed": 0}
    assert kb.get(f"{W}/documents", headers=headers()).json()[0]["byMeaning"] is True


def test_when_the_answer_fails_the_passages_are_still_shown(kb, outside):
    post(kb, "/documents", DOC)
    outside.ai_status = 429
    body = post(kb, "/ask", {"question": "What is the sale fee?"}).json()
    assert body["answer"] is None
    assert "Gemini answered 429" in body["note"]
    assert body["sources"]


def test_samples_are_added_once(kb, outside):
    assert post(kb, "/documents/samples").json()["added"] == 3
    assert post(kb, "/documents/samples").json()["added"] == 0
    outside.workspaces["acme"] = "Acme"
    assert post(kb, "/documents/samples", workspace="acme").status_code == 409


def test_migrations_run_once(make_client, database):
    for _ in range(2):
        with make_client(database_url=database) as client:
            assert titles(client) == []
    with psycopg.connect(database) as conn:
        assert conn.execute("SELECT count(*) FROM agents.schema_migrations").fetchone() == (2,)  # one row for each file


# A small evaluation of the search itself, by words only, so it needs no AI. The model is given five passages; the right
# section must always be in the first three, and first for at least eight of these ten (the Day 25 baseline).
QUESTIONS = [
    ("harbourline", "What percentage is your sale fee?", "Selling"),
    ("harbourline", "How much notice do you need for a valuation?", "Valuations"),
    ("harbourline", "When do I get my deposit back?", "Moving out"),
    ("harbourline", "Are pets allowed?", "Pets"),
    ("northpaw", "Can a customer return an opened bag?", "Returns"),
    ("northpaw", "How long does the puppy training club last?", "Puppy Training Club"),
    ("northpaw", "What is the minimum wholesale order?", "Wholesale accounts"),
    ("falcon", "What are the term fees for U12?", "Term fees"),
    ("falcon", "Can we make up missed sessions?", "Absence"),
    ("falcon", "كم الرسوم؟", "الرسوم"),
]


@pytest.fixture
def words_only(make_client, database, outside):
    outside.workspaces |= {"northpaw": "Northpaw Treats", "falcon": "Falcon Sports Academy"}
    with make_client(database_url=database, ai_provider="") as client:
        for workspace in ("harbourline", "northpaw", "falcon"):
            assert post(client, "/documents/samples", workspace=workspace).json()["added"] == 3
        yield client


def test_the_search_finds_the_right_section(words_only):
    missed, first = [], 0
    for workspace, question, expected in QUESTIONS:
        sources = post(words_only, "/ask", {"question": question}, workspace).json()["sources"]
        headings = [s["heading"] for s in sources]
        if expected not in headings[:3]:
            missed.append((question, headings))
        first += headings[:1] == [expected]
    assert missed == []
    assert first >= 8
