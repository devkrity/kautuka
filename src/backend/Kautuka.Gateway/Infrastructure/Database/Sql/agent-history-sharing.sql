CREATE TABLE IF NOT EXISTS history_shared_chats(
    session_id TEXT PRIMARY KEY REFERENCES runtime_sessions(id) ON DELETE CASCADE
);
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-12.1';
