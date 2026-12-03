-- Automatic mobile versions of films (spec mobile-versions-of-films, WP B1): the smaller copies Library makes beside a film, and the
-- speed measurements that decide how many conversions this computer runs together.
--
-- media_versions holds one row per copy of a film's file: "mobile" (made automatically for every film) or "high" (1080p, made on demand
-- or by a Settings rule). The file itself lives beside the film (Title (Year) - Mobile.mp4), so after a move or rebuild a rescan finds the
-- copies by name and these rows are rebuilt; the person's own choices on a row (removed_on_purpose, keep_for_good) are kept while the
-- film's file is. progress_pct is 0 to 100. make_now_at is when a person asked for "Make now" (those go to the front of the queue, oldest
-- request first); it stays empty for automatic work. The three summaries say in words what the copy holds (picture, audio, subtitles).
CREATE TABLE media_versions (
    id                  BLOB    NOT NULL PRIMARY KEY,
    asset_id            BLOB    NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    label               TEXT    NOT NULL CHECK (label IN ('mobile', 'high')),
    state               TEXT    NOT NULL DEFAULT 'waiting' CHECK (state IN ('waiting', 'preparing', 'ready', 'failed', 'removed')),
    path                TEXT,
    size_bytes          INTEGER NOT NULL DEFAULT 0,
    progress_pct        INTEGER NOT NULL DEFAULT 0 CHECK (progress_pct BETWEEN 0 AND 100),
    picture_summary     TEXT,
    audio_summary       TEXT,
    subtitle_summary    TEXT,
    audio_language      TEXT,
    created_at          TEXT    NOT NULL,       -- ISO 8601 UTC
    last_used_at        TEXT,                   -- last streamed or downloaded; ISO 8601 UTC
    make_now_at         TEXT,                   -- when a person asked for it now; ISO 8601 UTC
    removed_on_purpose  INTEGER NOT NULL DEFAULT 0 CHECK (removed_on_purpose IN (0, 1)),
    keep_for_good       INTEGER NOT NULL DEFAULT 0 CHECK (keep_for_good IN (0, 1)),
    warned_at           TEXT,                   -- when the clean-up warning for this copy was first shown; ISO 8601 UTC
    last_error          TEXT,
    retry_count         INTEGER NOT NULL DEFAULT 0,
    UNIQUE (asset_id, label)
);
CREATE INDEX idx_media_versions_state_label ON media_versions(state, label);

-- The newest conversion speed measured for one computer (its hardware fingerprint), encoder and quality: how many times faster than the
-- film's running time one conversion ran. "Measure first, never guess": no automatic conversion starts without a usable row here.
CREATE TABLE conversion_speed_measurements (
    hardware_fingerprint  TEXT NOT NULL,
    encoder               TEXT NOT NULL,
    quality               TEXT NOT NULL CHECK (quality IN ('mobile', 'high')),
    times_real_time       REAL NOT NULL,
    measured_at           TEXT NOT NULL,        -- ISO 8601 UTC
    PRIMARY KEY (hardware_fingerprint, encoder, quality)
);
