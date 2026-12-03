-- Kept fixes for shows and albums, and fixes already in the Library (spec backup-and-restore Version 11, D27 to D32).
--
-- A locked or rejected match on a show or album has no file of its own, so it is kept by a few of the files under it: kept_fixes gains the kind
-- 'parent_match', stored once for each of those files (the same fix text in each row), so whichever file is identified first finds it. The kind is
-- part of a CHECK, which SQLite cannot change in place, so the table is rebuilt with every row and column kept.
CREATE TABLE kept_fixes_v11 (
    fingerprint   TEXT NOT NULL CHECK (length(fingerprint) = 64),
    kind          TEXT NOT NULL CHECK (kind IN ('match', 'series_placement', 'episode_coverage', 'edition_move', 'parent_match')),
    fix_json      TEXT NOT NULL,
    kept_at       TEXT NOT NULL,   -- ISO 8601 UTC, when the fix was brought in
    deferred_at   TEXT,
    settled_tries INTEGER NOT NULL DEFAULT 0,
    last_tried_at TEXT,
    PRIMARY KEY (fingerprint, kind)
) WITHOUT ROWID;
INSERT INTO kept_fixes_v11 (fingerprint, kind, fix_json, kept_at, deferred_at, settled_tries, last_tried_at)
    SELECT fingerprint, kind, fix_json, kept_at, deferred_at, settled_tries, last_tried_at FROM kept_fixes;
DROP TABLE kept_fixes;
ALTER TABLE kept_fixes_v11 RENAME TO kept_fixes;

-- A fix whose file was already in the Library when the backup was restored is queued to be applied (deferred_at is when). One whose file already
-- held a different locked choice of its own is left unapplied, and fixes_kept_current counts them for the restore summary (D31).
ALTER TABLE backup_restores ADD COLUMN fixes_kept_current INTEGER NOT NULL DEFAULT 0;
