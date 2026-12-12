CREATE TABLE organization_documents (
    id TEXT PRIMARY KEY NOT NULL,
    file_name TEXT NOT NULL,
    section_count INTEGER NOT NULL,
    updated_at TEXT NOT NULL,
    updated_by TEXT NOT NULL,
    revision INTEGER NOT NULL
);
CREATE TABLE organization_sections (
    row_id INTEGER PRIMARY KEY,
    document_id TEXT NOT NULL REFERENCES organization_documents(id) ON DELETE CASCADE,
    heading TEXT NOT NULL,
    passage TEXT NOT NULL
);
CREATE INDEX idx_organization_sections_document ON organization_sections(document_id);
CREATE VIRTUAL TABLE organization_passages USING fts5(heading, passage, content='organization_sections', content_rowid='row_id', tokenize='porter unicode61');
CREATE TRIGGER organization_sections_insert AFTER INSERT ON organization_sections BEGIN
    INSERT INTO organization_passages(rowid,heading,passage) VALUES(new.row_id,new.heading,new.passage);
END;
CREATE TRIGGER organization_sections_delete AFTER DELETE ON organization_sections BEGIN
    INSERT INTO organization_passages(organization_passages,rowid,heading,passage) VALUES('delete',old.row_id,old.heading,old.passage);
END;
