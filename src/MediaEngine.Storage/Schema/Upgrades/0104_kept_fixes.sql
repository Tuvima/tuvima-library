-- Kept fixes (spec backup-and-restore D21, D22, WP7): the structural fixes a person made (a locked or rejected match, a locked Series placement,
-- which episodes a file covers, an edition moved to another title), brought in by a restored backup and waiting to be applied when the file they are
-- about returns. A fix is pinned to the exact file by its fingerprint (media_assets.content_hash, SHA-256 hex, lower case) and names its target by
-- canonical id (Wikidata id first, then other ids), never by a catalogue row id, so it survives a rescan that gives every row a new id. There is no
-- foreign key: the file need not be in the Library yet. fix_json is the fix as the backup carries it (the target and the choice, nothing else).
-- The table holds only fixes that came in with a restore; a backup also reads the live fixes straight from the catalogue.
CREATE TABLE kept_fixes (
    fingerprint TEXT NOT NULL CHECK (length(fingerprint) = 64),
    kind        TEXT NOT NULL CHECK (kind IN ('match', 'series_placement', 'episode_coverage', 'edition_move')),
    fix_json    TEXT NOT NULL,
    kept_at     TEXT NOT NULL,   -- ISO 8601 UTC, when the fix was brought in
    PRIMARY KEY (fingerprint, kind)
) WITHOUT ROWID;
