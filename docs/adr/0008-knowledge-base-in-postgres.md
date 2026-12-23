# ADR 0008: The knowledge base lives in the same Postgres, and answers must name their passages

Date: 23 Dec 2026 (Day 25). Status: accepted.

## Context

The agents (Day 26 on) need each business's own facts: fees, policies, FAQs. A language model doesn't know them and will
guess. The usual answer is RAG: find the passages that match a question and let the model answer from those alone. That
needs a place to store passages and search them by meaning.

## Decision

1. Documents and passages are tables in a schema `agents` in the existing Postgres, with the **pgvector** extension. No
   new database service. Locally and in CI the image is `pgvector/pgvector` for the same Postgres 17; Neon has the
   extension built in.
2. Every row carries its workspace and every query names it. Tests check that one workspace never sees another's.
3. The search is **hybrid**: by meaning (Gemini embeddings, 768 numbers) and by words (Postgres full-text), merged by
   rank. Words catch exact names and codes; meaning catches other wordings. With no AI key the words still work.
4. The model sees at most five passages. Its answer is shown only if it names the passages it used and every figure in it
   stands in them or in the question. Otherwise the answer is held back and the passages are shown.
5. Embeddings are compared one by one (no vector index). A workspace has at most 50 documents, so this is fast and exact.
6. Schema changes are numbered SQL files applied once each, in place of a Python ORM and its migration tool.

## Consequences

- The service still starts without a database; only the knowledge base answers 503 until `DATABASE_URL` is set.
- The text of the documents goes to Gemini when they are added and when they are used in an answer. Don't add documents
  with personal data. Emails and phone numbers in questions are masked first.
- Changing the embedding model means indexing again: the page offers it, because each document records its model.
- The figure check finds wrong numbers, not wrong words. Day 27's checker model covers more.

## Alternatives considered

| Option | Why not |
| --- | --- |
| Pinecone, Qdrant or another vector database | One more service, account and copy of the data, for a few hundred passages |
| Meaning only | Weak on codes, names and exact amounts, and useless when Gemini is down |
| Whole documents in the prompt | Costs more for each question and can't point at the paragraph |
| LangChain's loaders and retrievers | Hides the steps this project is meant to show; the code here is short |
