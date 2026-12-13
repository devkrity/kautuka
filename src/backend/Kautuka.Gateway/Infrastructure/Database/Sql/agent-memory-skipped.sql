CREATE TABLE IF NOT EXISTS memory_skipped_extractions (
    owner_user_id TEXT NOT NULL,
    candidate_id TEXT NOT NULL,
    session_id TEXT,
    PRIMARY KEY (owner_user_id, candidate_id)
) WITHOUT ROWID;
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-04.2';
