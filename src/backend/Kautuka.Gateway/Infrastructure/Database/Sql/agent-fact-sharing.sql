CREATE TABLE IF NOT EXISTS memory_shared_facts (
    fact_id TEXT NOT NULL PRIMARY KEY REFERENCES runtime_memory_facts(id) ON DELETE CASCADE
);
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-12.3';
