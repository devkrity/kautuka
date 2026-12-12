CREATE TABLE personal_memory (
    row_id INTEGER PRIMARY KEY,
    owner_user_id TEXT NOT NULL REFERENCES runtime_users(user_id) ON DELETE CASCADE,
    id TEXT NOT NULL,
    title TEXT NOT NULL,
    content TEXT NOT NULL,
    category TEXT NOT NULL,
    subject_key TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE(owner_user_id, id)
);
CREATE VIRTUAL TABLE personal_search USING fts5(title, content, content='personal_memory', content_rowid='row_id');
CREATE TRIGGER personal_search_insert AFTER INSERT ON personal_memory BEGIN
    INSERT INTO personal_search(rowid,title,content) VALUES(new.row_id,new.title,new.content);
END;
CREATE TRIGGER personal_search_delete AFTER DELETE ON personal_memory BEGIN
    INSERT INTO personal_search(personal_search,rowid,title,content) VALUES('delete',old.row_id,old.title,old.content);
END;
CREATE TRIGGER personal_search_update AFTER UPDATE OF title,content ON personal_memory BEGIN
    INSERT INTO personal_search(personal_search,rowid,title,content) VALUES('delete',old.row_id,old.title,old.content);
    INSERT INTO personal_search(rowid,title,content) VALUES(new.row_id,new.title,new.content);
END;
