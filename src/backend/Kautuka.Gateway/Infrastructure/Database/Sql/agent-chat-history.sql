CREATE VIEW IF NOT EXISTS history_owner_messages AS
SELECT rowid AS message_rowid, json_extract(message_json,'$.content') AS content
FROM runtime_session_messages
WHERE json_extract(message_json,'$.role')='user'
  AND json_extract(message_json,'$.source')='narad'
  AND json_extract(message_json,'$.internal')=0
  AND json_extract(message_json,'$.compact')=0
  AND substr(ltrim(json_extract(message_json,'$.content')),1,1)<>'/';
CREATE VIRTUAL TABLE IF NOT EXISTS history_search USING fts5(content, content='history_owner_messages', content_rowid='message_rowid');
CREATE TRIGGER IF NOT EXISTS history_insert AFTER INSERT ON runtime_session_messages BEGIN
    INSERT INTO history_search(rowid,content)
    SELECT message_rowid,content FROM history_owner_messages WHERE message_rowid=new.rowid;
END;
CREATE TRIGGER IF NOT EXISTS history_delete BEFORE DELETE ON runtime_session_messages BEGIN
    INSERT INTO history_search(history_search,rowid,content)
    SELECT 'delete',message_rowid,content FROM history_owner_messages WHERE message_rowid=old.rowid;
END;
CREATE TRIGGER IF NOT EXISTS history_before_update BEFORE UPDATE ON runtime_session_messages BEGIN
    INSERT INTO history_search(history_search,rowid,content)
    SELECT 'delete',message_rowid,content FROM history_owner_messages WHERE message_rowid=old.rowid;
END;
CREATE TRIGGER IF NOT EXISTS history_after_update AFTER UPDATE ON runtime_session_messages BEGIN
    INSERT INTO history_search(rowid,content)
    SELECT message_rowid,content FROM history_owner_messages WHERE message_rowid=new.rowid;
END;
INSERT INTO history_search(history_search) VALUES('rebuild');
CREATE TABLE IF NOT EXISTS history_recall_cutoff(owner_user_id TEXT PRIMARY KEY, changed_at TEXT NOT NULL);
INSERT INTO history_recall_cutoff
SELECT owner_user_id,MAX(deleted_at) FROM (
    SELECT owner_user_id,deleted_at FROM memory_deleted_claims
    UNION ALL SELECT owner_user_id,deleted_at FROM memory_extraction_cutoff
) GROUP BY owner_user_id
ON CONFLICT(owner_user_id) DO UPDATE SET changed_at=excluded.changed_at
WHERE julianday(excluded.changed_at)>julianday(changed_at);
CREATE TRIGGER IF NOT EXISTS history_fact_deleted BEFORE DELETE ON runtime_memory_facts BEGIN
    INSERT INTO history_recall_cutoff VALUES(old.owner_user_id,strftime('%Y-%m-%dT%H:%M:%fZ','now'))
    ON CONFLICT(owner_user_id) DO UPDATE SET changed_at=excluded.changed_at;
END;
CREATE TRIGGER IF NOT EXISTS history_fact_corrected BEFORE UPDATE OF content,title ON runtime_memory_facts
WHEN old.content<>new.content OR old.title<>new.title BEGIN
    INSERT INTO history_recall_cutoff VALUES(old.owner_user_id,strftime('%Y-%m-%dT%H:%M:%fZ','now'))
    ON CONFLICT(owner_user_id) DO UPDATE SET changed_at=excluded.changed_at;
END;
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-11.1';
