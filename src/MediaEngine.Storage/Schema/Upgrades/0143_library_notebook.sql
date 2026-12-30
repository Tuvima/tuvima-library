-- Notebook reads native saves in place. Personal organization never changes
-- a bookmark's audience, its label, or the note in a shared bookmark set.
ALTER TABLE reader_highlights ADD COLUMN notebook TEXT;
ALTER TABLE reader_highlights ADD COLUMN notebook_hash TEXT;
ALTER TABLE audiobook_bookmarks ADD COLUMN notebook TEXT;
ALTER TABLE audiobook_bookmarks ADD COLUMN notebook_hash TEXT;

CREATE INDEX ix_highlights_notebook ON reader_highlights(user_id, created_at);
CREATE INDEX ix_bookmarks_notebook ON audiobook_bookmarks(profile_id, created_at) WHERE is_global=0;

CREATE TRIGGER notebook_highlight_origin AFTER INSERT ON reader_highlights
WHEN NEW.notebook_hash IS NULL
BEGIN
    UPDATE reader_highlights SET notebook_hash=(SELECT content_hash FROM media_assets WHERE id=NEW.asset_id)
    WHERE id=NEW.id;
END;

CREATE TRIGGER notebook_bookmark_origin AFTER INSERT ON audiobook_bookmarks
WHEN NEW.notebook_hash IS NULL
BEGIN
    UPDATE audiobook_bookmarks SET notebook_hash=(SELECT content_hash FROM media_assets WHERE id=NEW.asset_id)
    WHERE id=NEW.id;
END;

-- Freeze the initial file reference before the ingestion pipeline replaces
-- bytes at the same address. A rename of the same file needs no update.
CREATE TRIGGER notebook_preserve_version BEFORE UPDATE OF content_hash ON media_assets
WHEN OLD.content_hash <> NEW.content_hash
BEGIN
    UPDATE reader_highlights SET notebook_hash=OLD.content_hash
    WHERE asset_id=OLD.id AND notebook_hash IS NULL;
    UPDATE audiobook_bookmarks SET notebook_hash=OLD.content_hash
    WHERE asset_id=OLD.id AND notebook_hash IS NULL;
END;

CREATE TABLE notebook_annotations (
    id BLOB NOT NULL PRIMARY KEY,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    original_hash TEXT NOT NULL,
    source_json TEXT NOT NULL,
    notebook TEXT,
    import_key TEXT,
    created_at TEXT NOT NULL,
    UNIQUE(profile_id,asset_id,import_key)
);
