-- Disposable display labels for existing chapter markers, never source edits.
CREATE TABLE audiobook_headings (
    audio_id BLOB PRIMARY KEY NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    content_hash TEXT NOT NULL,
    book_id BLOB,
    next_marker INTEGER NOT NULL DEFAULT 0,
    titles_json TEXT NOT NULL DEFAULT '[]',
    retry_after INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY(book_id, audio_id) REFERENCES reading_sync_pairs(book_id, audio_id) ON DELETE CASCADE
);

CREATE TRIGGER clear_replaced_headings AFTER UPDATE OF content_hash, edition_id, status, is_orphaned ON media_assets
WHEN OLD.content_hash <> NEW.content_hash OR OLD.edition_id <> NEW.edition_id
     OR NEW.status <> 'Normal' OR NEW.is_orphaned <> 0
BEGIN
    DELETE FROM audiobook_headings WHERE audio_id = OLD.id;
END;

CREATE TRIGGER clear_unpaired_headings AFTER INSERT ON reading_sync_pairs
BEGIN
    DELETE FROM audiobook_headings WHERE audio_id = NEW.audio_id AND book_id IS NULL;
END;
