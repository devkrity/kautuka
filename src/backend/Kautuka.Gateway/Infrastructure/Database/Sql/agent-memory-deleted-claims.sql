CREATE TABLE IF NOT EXISTS memory_deleted_claims (
    owner_user_id TEXT NOT NULL,
    fingerprint TEXT NOT NULL,
    deleted_at TEXT NOT NULL,
    PRIMARY KEY(owner_user_id, fingerprint)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS memory_fact_evidence (
    fact_id TEXT PRIMARY KEY REFERENCES runtime_memory_facts(id) ON DELETE CASCADE,
    fingerprint TEXT NOT NULL
) WITHOUT ROWID;
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-04.3';
