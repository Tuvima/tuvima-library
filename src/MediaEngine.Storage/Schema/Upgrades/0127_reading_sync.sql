-- Edition-local cache. No transcript, book text, account or playback history.
CREATE TABLE reading_sync_pairs (
    book_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    audio_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    revision TEXT NOT NULL,
    duration_ms INTEGER NOT NULL DEFAULT 0,
    retry_at INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (book_id, audio_id)
);
CREATE INDEX ix_reading_sync_audio ON reading_sync_pairs(audio_id);

CREATE TABLE reading_sync_windows (
    book_id BLOB NOT NULL,
    audio_id BLOB NOT NULL,
    start_ms INTEGER NOT NULL,
    priority INTEGER NOT NULL,
    result_json TEXT,
    retry_at INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (book_id, audio_id, start_ms),
    FOREIGN KEY (book_id, audio_id) REFERENCES reading_sync_pairs(book_id, audio_id) ON DELETE CASCADE
);
CREATE INDEX ix_reading_sync_pending ON reading_sync_windows(priority, retry_at)
    WHERE result_json IS NULL;

CREATE TRIGGER reading_sync_invalidate AFTER UPDATE OF content_hash, edition_id, status, is_orphaned ON media_assets
WHEN OLD.content_hash <> NEW.content_hash OR OLD.edition_id <> NEW.edition_id
     OR NEW.status <> 'Normal' OR NEW.is_orphaned <> 0
BEGIN
    DELETE FROM reading_sync_pairs WHERE book_id = NEW.id OR audio_id = NEW.id;
END;
