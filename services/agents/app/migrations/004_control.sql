-- Day 28: how far the agents may go in each workspace, the stop switch, and what they did or want to do.
CREATE TABLE agents.controls (
    workspace  text PRIMARY KEY,                   -- no row = running, and every agent asks first
    stopped    boolean NOT NULL DEFAULT false,
    stopped_by text,
    stopped_at timestamptz,
    levels     jsonb NOT NULL DEFAULT '{}'         -- {"triage": "alone"}: alone, ask or never
);

CREATE TABLE agents.control_log (                  -- who changed a level or used the switch
    id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    workspace text NOT NULL,
    at        timestamptz NOT NULL DEFAULT now(),
    who       text NOT NULL,
    what      text NOT NULL
);
CREATE INDEX control_log_workspace ON agents.control_log (workspace, id DESC);

CREATE TABLE agents.actions (
    id         uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    run_id     uuid NOT NULL REFERENCES agents.runs (id) ON DELETE CASCADE,
    workspace  text NOT NULL,
    agent      text NOT NULL,
    kind       text NOT NULL,                      -- drafts, report or gap
    label      text NOT NULL,                      -- what it does, in words
    payload    jsonb NOT NULL,                     -- exactly what is done or sent
    status     text NOT NULL,                      -- Waiting, Working, Done, Failed, Declined or Stopped
    created_at timestamptz NOT NULL DEFAULT now(),
    decided_by text,                               -- who said yes or no; empty = the agent acted alone
    decided_at timestamptz,
    result     text
);
CREATE INDEX actions_run ON agents.actions (run_id, created_at);
CREATE INDEX actions_workspace ON agents.actions (workspace, created_at DESC);
