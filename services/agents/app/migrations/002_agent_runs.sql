-- Day 26: the agent team. One row for each task given to the team, and one for every single thing an agent did.
CREATE TABLE agents.runs (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    workspace   text NOT NULL,
    task        text NOT NULL,
    status      text NOT NULL DEFAULT 'Running',   -- Running, Done, Failed or Interrupted
    started_by  text NOT NULL,                     -- the user's id: a seat sees only its own runs
    started_by_name text NOT NULL,
    started_at  timestamptz NOT NULL DEFAULT now(),
    finished_at timestamptz,
    answer      text,
    note        text,
    results     jsonb NOT NULL DEFAULT '[]'        -- what each specialist handed back
);
CREATE INDEX runs_workspace ON agents.runs (workspace, started_at DESC);

CREATE TABLE agents.run_steps (
    id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    run_id        uuid NOT NULL REFERENCES agents.runs (id) ON DELETE CASCADE,
    at            timestamptz NOT NULL DEFAULT now(),
    agent         text NOT NULL,                   -- manager, triage, research or reporting
    action        text NOT NULL,                   -- Decided, Read, Asked the AI, Held back, Finished or Failed
    detail        text NOT NULL,
    input_tokens  int NOT NULL DEFAULT 0,
    output_tokens int NOT NULL DEFAULT 0,
    cost_usd      numeric(12, 6) NOT NULL DEFAULT 0,
    ms            int NOT NULL DEFAULT 0
);
CREATE INDEX run_steps_run ON agents.run_steps (run_id, id);
