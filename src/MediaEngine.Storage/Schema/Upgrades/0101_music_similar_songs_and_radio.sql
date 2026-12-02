-- Similar songs and radio (spec music-similar-songs-and-radio): a small stored fingerprint per song, each person's radio setting, and the
-- optional internet radio directory's switch and favourites.
--
-- song_fingerprints holds what the Engine compares to find songs that fit together: the song's tags (genre, mood words, year, credited artists,
-- album) as JSON, and, once a local sound analyser is installed, a small vector of the song's sound. Every row is rebuilt from the library's own
-- data, so it is never backed up; sound_vector and sound_analyser stay empty until a sound analyser exists. fingerprint_version lets a changed
-- recipe rebuild every row in the background.
CREATE TABLE song_fingerprints (
    work_id              BLOB    NOT NULL PRIMARY KEY REFERENCES works(id) ON DELETE CASCADE,
    fingerprint_version  INTEGER NOT NULL,
    tags_json            TEXT    NOT NULL,
    sound_vector         BLOB,
    sound_analyser       TEXT,
    analysed_at          TEXT    NOT NULL       -- ISO 8601 UTC
);
CREATE INDEX idx_song_fingerprints_version ON song_fingerprints(fingerprint_version);

-- One row per person once they move the Familiar / Mixed / Adventurous slider; a person with no row gets Mixed.
CREATE TABLE profile_radio_settings (
    profile_id  BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    variety     TEXT NOT NULL DEFAULT 'Mixed' CHECK (variety IN ('Familiar', 'Mixed', 'Adventurous')),
    updated_at  TEXT NOT NULL                   -- ISO 8601 UTC
);

-- Internet radio is off until an administrator turns it on (it contacts the open Radio Browser directory and the stations themselves).
-- The single row (id = 1) exists once an administrator has chosen; no row means off.
CREATE TABLE internet_radio_settings (
    id          INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
    enabled     INTEGER NOT NULL DEFAULT 0 CHECK (enabled IN (0, 1)),
    updated_at  TEXT    NOT NULL                -- ISO 8601 UTC
);

-- A person's favourite stations. The station is kept as the directory described it when it was favourited, so the list still reads when
-- the directory cannot be reached; the directory's own station id (a UUID) is the key.
CREATE TABLE internet_radio_favourites (
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    station_uuid  TEXT NOT NULL,
    name          TEXT NOT NULL,
    stream_url    TEXT NOT NULL,
    homepage_url  TEXT,
    favicon_url   TEXT,
    country       TEXT,
    tags          TEXT,
    codec         TEXT,
    bitrate_kbps  INTEGER,
    added_at      TEXT NOT NULL,                -- ISO 8601 UTC
    PRIMARY KEY (profile_id, station_uuid)
);
