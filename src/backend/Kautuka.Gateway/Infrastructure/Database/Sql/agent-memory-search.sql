CREATE VIRTUAL TABLE IF NOT EXISTS memory_search USING fts5(title, category, content, content='runtime_memory_facts', content_rowid='rowid');
CREATE TRIGGER IF NOT EXISTS memory_search_insert AFTER INSERT ON runtime_memory_facts BEGIN
    INSERT INTO memory_search(rowid,title,category,content) VALUES(new.rowid,new.title,new.category,new.content);
END;
CREATE TRIGGER IF NOT EXISTS memory_search_delete AFTER DELETE ON runtime_memory_facts BEGIN
    INSERT INTO memory_search(memory_search,rowid,title,category,content) VALUES('delete',old.rowid,old.title,old.category,old.content);
END;
CREATE TRIGGER IF NOT EXISTS memory_search_update AFTER UPDATE OF title,category,content ON runtime_memory_facts BEGIN
    INSERT INTO memory_search(memory_search,rowid,title,category,content) VALUES('delete',old.rowid,old.title,old.category,old.content);
    INSERT INTO memory_search(rowid,title,category,content) VALUES(new.rowid,new.title,new.category,new.content);
END;
CREATE TABLE IF NOT EXISTS memory_extraction_cutoff(owner_user_id TEXT PRIMARY KEY, deleted_at TEXT NOT NULL);
INSERT INTO memory_search(memory_search) VALUES('rebuild');
UPDATE agent_store_schema SET schema_id='agent-store-2026-12-04.1';
