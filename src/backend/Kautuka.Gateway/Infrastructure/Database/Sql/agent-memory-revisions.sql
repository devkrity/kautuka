CREATE TABLE IF NOT EXISTS memory_fact_revisions (
    fact_id TEXT NOT NULL REFERENCES runtime_memory_facts(id) ON DELETE CASCADE,
    replacement_id TEXT NOT NULL PRIMARY KEY,
    title TEXT NOT NULL,
    content TEXT NOT NULL,
    category TEXT NOT NULL,
    confidence REAL NOT NULL,
    session_id TEXT,
    evidence_fingerprint TEXT,
    source_quote TEXT,
    subject_key TEXT,
    updated_at TEXT NOT NULL,
    replaced_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS memory_fact_revisions_fact ON memory_fact_revisions(fact_id);
CREATE TABLE IF NOT EXISTS memory_applied_extraction_jobs (job_id TEXT PRIMARY KEY);

CREATE TABLE IF NOT EXISTS memory_fact_quotes (
    fact_id TEXT PRIMARY KEY REFERENCES runtime_memory_facts(id) ON DELETE CASCADE,
    source_quote TEXT NOT NULL,
    subject_key TEXT
);

CREATE TRIGGER IF NOT EXISTS memory_fact_invalidate_quote AFTER UPDATE OF content ON runtime_memory_facts
WHEN old.content<>new.content BEGIN
    DELETE FROM memory_fact_quotes WHERE fact_id=old.id;
END;

-- Natural changes preserve the original conversation. Owner edits still fence off prior evidence.
DROP TRIGGER history_fact_corrected;
CREATE TRIGGER history_fact_corrected BEFORE UPDATE OF content,title ON runtime_memory_facts
WHEN (old.content<>new.content OR old.title<>new.title) AND NOT EXISTS (
    SELECT 1 FROM memory_fact_revisions r WHERE r.fact_id=old.id
        AND r.updated_at=old.updated_at AND r.replaced_at=new.updated_at
) BEGIN
    INSERT INTO history_recall_cutoff VALUES(old.owner_user_id,strftime('%Y-%m-%dT%H:%M:%fZ','now'))
    ON CONFLICT(owner_user_id) DO UPDATE SET changed_at=excluded.changed_at;
END;
-- Only the active quote participates in correction search. Archived evidence never enters this index.
CREATE VIRTUAL TABLE IF NOT EXISTS memory_quote_search USING fts5(source_quote, content='memory_fact_quotes', content_rowid='rowid');
CREATE TRIGGER IF NOT EXISTS memory_quote_insert AFTER INSERT ON memory_fact_quotes BEGIN
    INSERT INTO memory_quote_search(rowid,source_quote) VALUES(new.rowid,new.source_quote);
END;
CREATE TRIGGER IF NOT EXISTS memory_quote_delete AFTER DELETE ON memory_fact_quotes BEGIN
    INSERT INTO memory_quote_search(memory_quote_search,rowid,source_quote) VALUES('delete',old.rowid,old.source_quote);
END;
CREATE TRIGGER IF NOT EXISTS memory_quote_update AFTER UPDATE OF source_quote ON memory_fact_quotes BEGIN
    INSERT INTO memory_quote_search(memory_quote_search,rowid,source_quote) VALUES('delete',old.rowid,old.source_quote);
    INSERT INTO memory_quote_search(rowid,source_quote) VALUES(new.rowid,new.source_quote);
END;
INSERT INTO memory_quote_search(memory_quote_search) VALUES('rebuild');
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-12.2';
