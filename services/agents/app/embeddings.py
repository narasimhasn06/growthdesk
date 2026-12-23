"""Embeddings: a text turned into 768 numbers, so that texts about the same thing are close together.

That is what lets "How much do you charge to sell my house?" find a passage headed "Sales fees". Gemini makes them.
With AI off, or Claude as the provider (it has no embeddings), the knowledge base is searched by words only.
"""

import httpx

from .chunks import Chunk
from .config import Settings
from .errors import Problem
from .llm import Llm, post, provider_problem

MODEL = "gemini-embedding-2"
SIZE = 768  # as in the table: vector(768)
BATCH = 50


class Embeddings:
    def __init__(self, http: httpx.AsyncClient, settings: Settings, llm: Llm):
        self._http = http
        self._key = settings.gemini_api_key
        self._llm = llm

    @property
    def model(self) -> str:
        """The model's name, stored with each document; "" when there are no embeddings."""
        return MODEL if self._llm.provider == "Gemini" else ""

    async def documents(self, title: str, chunks: list[Chunk]) -> list[list[float]]:
        # This model reads its task from the text itself, in the form Google's documentation gives
        texts = [f"title: {title}{' - ' + c.heading if c.heading else ''} | text: {c.text}" for c in chunks]
        vectors: list[list[float]] = []
        for start in range(0, len(texts), BATCH):
            vectors += await self._embed(texts[start : start + BATCH])
        return vectors

    async def question(self, text: str) -> list[float]:
        return (await self._embed([f"task: question answering | query: {text}"]))[0]

    async def _embed(self, texts: list[str]) -> list[list[float]]:
        self._llm.take_slot()  # the same hourly cap as every other AI call
        name = f"models/{MODEL}"
        items = [{"model": name, "content": {"parts": [{"text": t}]}, "outputDimensionality": SIZE} for t in texts]
        try:
            res = await post(
                self._http,
                f"https://generativelanguage.googleapis.com/v1beta/{name}:batchEmbedContents",
                headers={"x-goog-api-key": self._key.get_secret_value()},
                json={"requests": items},
                timeout=60,
            )
            vectors = [e["values"] for e in res.json()["embeddings"]]
        except (httpx.HTTPError, ValueError, KeyError, TypeError) as e:
            raise provider_problem("Gemini", e) from e
        if len(vectors) != len(texts) or any(len(v) != SIZE for v in vectors):
            raise Problem(502, "Gemini gave embeddings of the wrong shape.")
        return vectors
