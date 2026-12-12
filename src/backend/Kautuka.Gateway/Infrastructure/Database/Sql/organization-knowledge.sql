CREATE TABLE organization_knowledge (
    row_id INTEGER PRIMARY KEY,
    id TEXT NOT NULL UNIQUE,
    title TEXT NOT NULL,
    content TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    updated_by TEXT NOT NULL,
    revision INTEGER NOT NULL
);
CREATE VIRTUAL TABLE organization_search USING fts5(title, content, content='organization_knowledge', content_rowid='row_id', tokenize='porter unicode61');
CREATE TRIGGER organization_search_insert AFTER INSERT ON organization_knowledge BEGIN
    INSERT INTO organization_search(rowid,title,content) VALUES(new.row_id,new.title,new.content);
END;
CREATE TRIGGER organization_search_delete AFTER DELETE ON organization_knowledge BEGIN
    INSERT INTO organization_search(organization_search,rowid,title,content) VALUES('delete',old.row_id,old.title,old.content);
END;
CREATE TRIGGER organization_search_update AFTER UPDATE OF title,content ON organization_knowledge BEGIN
    INSERT INTO organization_search(organization_search,rowid,title,content) VALUES('delete',old.row_id,old.title,old.content);
    INSERT INTO organization_search(rowid,title,content) VALUES(new.row_id,new.title,new.content);
END;
