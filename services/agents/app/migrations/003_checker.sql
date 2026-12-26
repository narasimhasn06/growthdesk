-- Day 27: what the second model said about a run's texts: Passed, Corrected or Unchecked. Empty = nothing to check.
ALTER TABLE agents.runs ADD COLUMN checked text;
