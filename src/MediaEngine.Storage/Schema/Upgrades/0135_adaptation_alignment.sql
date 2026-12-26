-- Cache positions only. A change of source obsoletes the entire review, including decisions.
CREATE TABLE adaptation_alignments (
    screen_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    book_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    revision TEXT NOT NULL,
    positions TEXT NOT NULL,
    PRIMARY KEY(screen_id, book_id, revision)
);

CREATE TABLE adaptation_reviews (
    screen_id BLOB NOT NULL,
    book_id BLOB NOT NULL,
    revision TEXT NOT NULL,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    version INTEGER NOT NULL,
    decisions TEXT NOT NULL,
    PRIMARY KEY(screen_id, book_id, revision, profile_id),
    FOREIGN KEY(screen_id, book_id, revision)
        REFERENCES adaptation_alignments(screen_id, book_id, revision) ON DELETE CASCADE
);

CREATE TRIGGER adaptation_source_changed AFTER UPDATE OF content_hash, edition_id, is_orphaned ON media_assets
WHEN NEW.content_hash IS NOT OLD.content_hash OR NEW.edition_id <> OLD.edition_id OR NEW.is_orphaned <> OLD.is_orphaned
BEGIN
    DELETE FROM adaptation_alignments WHERE screen_id = OLD.id OR book_id = OLD.id;
END;

CREATE TRIGGER adaptation_track_changed AFTER UPDATE OF source_stamp, state, line_count ON subtitle_index_tracks
WHEN NEW.source_stamp IS NOT OLD.source_stamp OR NEW.state <> OLD.state OR NEW.line_count <> OLD.line_count
BEGIN
    DELETE FROM adaptation_alignments WHERE screen_id = OLD.asset_id;
END;

CREATE TRIGGER adaptation_track_deleted AFTER DELETE ON subtitle_index_tracks
BEGIN
    DELETE FROM adaptation_alignments WHERE screen_id = OLD.asset_id;
END;
