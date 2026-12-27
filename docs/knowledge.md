# The knowledge base (Day 25)

Each workspace has its own documents on the **Agents** page. Managers add them, managers and seats ask questions, and
every answer names the passages it came from. Why it is built this way:
[ADR 0008](adr/0008-knowledge-base-in-postgres.md).

## Adding a document

1. `chunks.py` splits it into passages: whole paragraphs under one heading, up to about 900 characters.
2. `embeddings.py` asks Gemini (`gemini-embedding-2`) for 768 numbers for each passage. Texts about the same thing get
   numbers that are close together.
3. `knowledge.py` stores the document, its passages and the numbers in one transaction.

If Gemini doesn't answer, the document is saved and found by its words only; **Make searchable by meaning** finishes the job.

## Answering a question

```
question ─▶ mask emails and phone numbers
         ─▶ search by meaning (20 passages) + search by words (20) ─▶ merge by rank ─▶ best 5
         ─▶ Gemini or Claude: "answer from these passages only, and name them"
         ─▶ check: passages named? every figure found in them? ─▶ show, or hold back and show the passages
```

"Merge by rank" is reciprocal rank fusion: a passage scores 1/(60 + its place) in each list, so one that both searches
find rises to the top.

| What you see | What it means |
| --- | --- |
| An answer with passages under it | It passed the check |
| "The documents don't answer this." | The model found nothing in the passages |
| "No document mentions this." | Neither search found a passage |
| "The AI's answer was held back…" | It named no passage, or had a figure that isn't in them |
| "AI is off…" or "Gemini answered 429…" | The search worked, the model didn't; read the passages |

When the model is busy (503) the service tries twice more, after 1 and 3 seconds, before it says so. A 429 is our own
quota, so that one isn't tried again.

## Limits

- 50 documents a workspace, 60,000 characters each, .txt or .md (Markdown headings become sections). No PDF yet.
- A question with AI on makes two AI calls, inside the service's hourly cap (`AI_CALLS_PER_HOUR`, 60). The cost shown
  is the answer's; embeddings aren't counted.
- With Claude as the provider the search is by words only: Claude has no embeddings.
- The documents are sent to the AI provider. Keep personal data out of them.

## How well does it search?

Ten questions about the nine demo documents run in CI, by words only: the right section is always in the first three, and
first for 8 of 10. The model gets the first five. What it makes of them is measured with AI since Day 29, on six questions
([improvement.md](improvement.md)).

## Endpoints

| Endpoint | Who |
| --- | --- |
| `GET /api/agents/w/{ws}/documents`, `GET …/documents/{id}` | members |
| `POST …/documents`, `DELETE …/documents/{id}` | managers |
| `POST …/documents/samples`, `POST …/documents/index` | managers |
| `POST …/ask` | managers and seats |
