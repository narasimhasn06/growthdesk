"""Day 25's endpoints: the workspace's documents, and questions about them.

Any member can read the documents. Managers add and delete them. Managers and seats can ask, because each question
costs AI calls and the public demo login is a viewer.
"""

from typing import Annotated
from uuid import UUID

from fastapi import APIRouter, Request, Response
from pydantic import BaseModel, StringConstraints

from .deps import CurrentUser, CurrentWorkspace, ManagedWorkspace
from .errors import Problem
from .knowledge import Knowledge

router = APIRouter(prefix="/api/agents/w/{ws}")


class NewDocument(BaseModel):
    title: Annotated[str, StringConstraints(strip_whitespace=True, min_length=2, max_length=120)]
    text: Annotated[str, StringConstraints(strip_whitespace=True, min_length=20, max_length=60_000)]


class Question(BaseModel):
    question: Annotated[str, StringConstraints(strip_whitespace=True, min_length=3, max_length=500)]


def _knowledge(request: Request) -> Knowledge:
    return request.app.state.knowledge


@router.get("/documents")
async def documents(workspace: CurrentWorkspace, request: Request):
    return [
        {
            "id": d["id"], "title": d["title"], "addedBy": d["created_by"], "addedAt": d["created_at"],
            "characters": d["characters"], "passages": d["passages"], "byMeaning": d["by_meaning"],
        }
        for d in await _knowledge(request).documents(workspace.slug)
    ]


@router.post("/documents", status_code=201)
async def add_document(body: NewDocument, workspace: ManagedWorkspace, user: CurrentUser, request: Request):
    note = await _knowledge(request).add(workspace.slug, body.title, body.text, user.email or user.id)
    return {"added": 1, "note": note}


@router.post("/documents/samples")
async def add_samples(workspace: ManagedWorkspace, user: CurrentUser, request: Request):
    added, note = await _knowledge(request).add_samples(workspace.slug, user.email or user.id)
    return {"added": added, "note": note}


@router.post("/documents/index")
async def index_documents(workspace: ManagedWorkspace, request: Request):
    return {"indexed": await _knowledge(request).index(workspace.slug)}


@router.get("/documents/{document_id}")
async def document(document_id: UUID, workspace: CurrentWorkspace, request: Request):
    return await _knowledge(request).get(workspace.slug, document_id)


@router.delete("/documents/{document_id}", status_code=204)
async def delete_document(document_id: UUID, workspace: ManagedWorkspace, request: Request):
    await _knowledge(request).delete(workspace.slug, document_id)
    return Response(status_code=204)


@router.post("/ask")
async def ask(body: Question, workspace: CurrentWorkspace, request: Request):
    if not workspace.can_edit:
        raise Problem(403, "Your role in this workspace is read-only, so you can't ask questions.")
    return await _knowledge(request).ask(workspace, body.question)
