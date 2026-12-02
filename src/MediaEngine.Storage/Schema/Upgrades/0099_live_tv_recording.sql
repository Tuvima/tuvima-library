-- Live TV recording (spec live-tv-and-dvr WP4, WP5). A recording is a durable job row: the scheduler starts it at its time, the Engine records it with no screen
-- open, and after an Engine restart the row says what happened (resumed, or ended early with a plain note). Finished recordings are ordinary files in a folder an
-- administrator picked, then handed to the normal ingestion as TV (D5); nothing here is a second store for the video itself. Pre-release: nothing is carried across.

-- Where recordings are saved and which TV library they are filed into. One row (id 1); no row means recording is not set up yet.
CREATE TABLE live_tv_recording_settings (
    id                     INTEGER PRIMARY KEY CHECK (id = 1),
    recordings_folder      TEXT NULL,
    destination_library_id TEXT NULL,
    destination_source_id  TEXT NULL,
    updated_at             TEXT NOT NULL
);

-- The permission to record, given by the administrator per profile (D8). A profile with no row follows the default: allowed, except Kids profiles.
CREATE TABLE live_tv_recording_permissions (
    profile_id BLOB PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    allowed    INTEGER NOT NULL CHECK (allowed IN (0, 1)),
    updated_at TEXT NOT NULL
);

-- Series rules (D6): record every new episode (or every showing) of a show on a channel. One rule list.
CREATE TABLE live_tv_recording_rules (
    id                  BLOB PRIMARY KEY,
    profile_id          BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    scope               TEXT NOT NULL CHECK (scope IN ('series_new', 'series_all')),
    title               TEXT NOT NULL,
    title_key           TEXT NOT NULL,
    channel_id          BLOB NOT NULL,
    channel_name        TEXT NOT NULL,
    keep_last           INTEGER NULL CHECK (keep_last IS NULL OR keep_last >= 1),
    start_early_seconds INTEGER NOT NULL DEFAULT 0 CHECK (start_early_seconds >= 0),
    end_late_seconds    INTEGER NOT NULL DEFAULT 0 CHECK (end_late_seconds >= 0),
    status              TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'paused')),
    last_note           TEXT NULL,
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL
);

CREATE INDEX idx_live_tv_recording_rules_status ON live_tv_recording_rules(status);

-- One recording, scheduled or finished. Channel and source are copied by name so a finished recording outlives its channel; there is no foreign key to them.
-- status: scheduled (waiting for its time), conflict (the tuners are booked then; looked at again until the time comes), recording, recorded, partial (ended early,
-- the file is kept), failed (nothing usable), missed (it could not start, with the reason in status_note) and cancelled.
CREATE TABLE live_tv_recordings (
    id                  BLOB PRIMARY KEY,
    rule_id             BLOB NULL REFERENCES live_tv_recording_rules(id) ON DELETE SET NULL,
    profile_id          BLOB NULL REFERENCES profiles(id) ON DELETE SET NULL,
    channel_id          BLOB NOT NULL,
    channel_name        TEXT NOT NULL,
    source_id           BLOB NOT NULL,
    source_name         TEXT NOT NULL,
    title               TEXT NOT NULL,
    title_key           TEXT NOT NULL,
    subtitle            TEXT NULL,
    description         TEXT NULL,
    season_number       INTEGER NULL,
    episode_number      INTEGER NULL,
    content_rating      TEXT NULL,
    program_key         TEXT NOT NULL,
    program_starts_at   TEXT NOT NULL,
    program_ends_at     TEXT NOT NULL,
    starts_at           TEXT NOT NULL,
    ends_at             TEXT NOT NULL,
    status              TEXT NOT NULL DEFAULT 'scheduled' CHECK (status IN ('scheduled', 'conflict', 'recording', 'recorded', 'partial', 'failed', 'missed', 'cancelled')),
    status_note         TEXT NULL,
    attempts            INTEGER NOT NULL DEFAULT 0,
    file_path           TEXT NULL,
    file_bytes          INTEGER NOT NULL DEFAULT 0,
    started_at          TEXT NULL,
    finished_at         TEXT NULL,
    handed_to_library_at TEXT NULL,
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL
);

CREATE INDEX idx_live_tv_recordings_status_start ON live_tv_recordings(status, starts_at);
CREATE INDEX idx_live_tv_recordings_source_time ON live_tv_recordings(source_id, starts_at, ends_at);
CREATE INDEX idx_live_tv_recordings_program ON live_tv_recordings(channel_id, program_key);
CREATE INDEX idx_live_tv_recordings_rule ON live_tv_recordings(rule_id, program_starts_at);
CREATE INDEX idx_live_tv_recordings_show ON live_tv_recordings(title_key, program_starts_at);
