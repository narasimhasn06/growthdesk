"""Splitting a document into passages.

A passage is one or more whole paragraphs under one heading, up to about 900 characters: short enough that a match
means something, long enough to answer from. A paragraph is only cut, at the end of a sentence, when it is longer
than that by itself.
"""

import re
from dataclasses import dataclass

MAX_CHARS = 900
HEADING = re.compile(r"(#{1,6})\s+(.+?)\s*#*")
SENTENCE_END = re.compile(r"(?<=[.!?\u061f])\s+")


@dataclass(frozen=True)
class Chunk:
    heading: str  # "Lettings > Deposits"; "" before the first heading
    text: str


def split(title: str, body: str) -> list[Chunk]:
    chunks: list[Chunk] = []
    path: list[tuple[int, str]] = []  # the headings we are under, outermost first
    waiting: list[str] = []  # paragraphs not yet in a chunk

    def flush() -> None:
        if waiting:
            chunks.append(Chunk(" > ".join(h for _, h in path), "\n\n".join(waiting)))
            waiting.clear()

    for kind, text in _blocks(body):
        if kind:  # a heading of this level closes the ones at its level and below
            flush()
            path = [p for p in path if p[0] < kind]
            if text.casefold() != title.casefold():
                path.append((kind, text))
            continue
        for piece in _pieces(text):
            if waiting and sum(len(w) + 2 for w in waiting) + len(piece) > MAX_CHARS:
                flush()
            waiting.append(piece)
    flush()
    return chunks


def _blocks(body: str):
    """(level, text) for a heading, (0, text) for a paragraph."""
    paragraph: list[str] = []
    for line in [*body.splitlines(), ""]:
        heading = HEADING.fullmatch(line.strip())
        if (heading or not line.strip()) and paragraph:
            yield 0, "\n".join(paragraph)
            paragraph = []
        if heading:
            yield len(heading[1]), heading[2]
        elif line.strip():
            paragraph.append(line.rstrip())


def _pieces(paragraph: str) -> list[str]:
    if len(paragraph) <= MAX_CHARS:
        return [paragraph]
    pieces, current = [], ""
    for sentence in SENTENCE_END.split(paragraph):
        while len(sentence) > MAX_CHARS:  # no full stops: cut at a space
            cut = sentence.rfind(" ", 1, MAX_CHARS)
            cut = cut if cut > 0 else MAX_CHARS
            pieces += [p for p in (current, sentence[:cut]) if p]
            current, sentence = "", sentence[cut:].strip()
        if current and len(current) + 1 + len(sentence) > MAX_CHARS:
            pieces.append(current)
            current = sentence
        else:
            current = f"{current} {sentence}".strip()
    return [*pieces, current] if current else pieces
