-- Day 25: the knowledge base. pgvector adds the `vector` column type and the <=> (cosine distance) operator.
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE agents.documents (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace       text NOT NULL,                       -- the workspace's slug, as in the web address
    title           text NOT NULL,
    body            text NOT NULL,
    created_by      text NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    embedding_model text                                 -- empty = found by its words only, until it is indexed
);
CREATE UNIQUE INDEX documents_one_title ON agents.documents (workspace, lower(title));

-- A document is searched in passages, so an answer can point at the paragraph it came from.
CREATE TABLE agents.chunks (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    document_id uuid NOT NULL REFERENCES agents.documents (id) ON DELETE CASCADE,
    workspace   text NOT NULL,
    position    int  NOT NULL,
    heading     text NOT NULL,
    body        text NOT NULL,
    embedding   vector(768),
    -- Postgres keeps this up to date by itself; a match in the heading counts for more
    words       tsvector GENERATED ALWAYS AS (
        setweight(to_tsvector('english', heading), 'A') || setweight(to_tsvector('english', body), 'B')) STORED
);
CREATE INDEX chunks_words ON agents.chunks USING gin (words);
CREATE INDEX chunks_workspace ON agents.chunks (workspace);
CREATE INDEX chunks_document ON agents.chunks (document_id);
-- No index on `embedding`: with at most a few thousand passages a workspace, comparing them all is fast and exact.
