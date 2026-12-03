-- Player conveniences (spec player-conveniences): what a person chose for one show, one file's subtitle timing, and a person's own names for
-- audio and subtitle tracks. Nothing here changes a media file; every row belongs to one profile and goes with the profile.
--
-- profile_show_playback_choices: one row per (profile, show). show_id is the top Work above the title being watched (the show for an
-- episode, the film itself for a film), so the choice follows the person to the next episode and to every device. audio_language and
-- subtitle_language hold the language the person picked ("Use for this show"); subtitle_language 'off' means no subtitles for this show.
-- style_json is the optional "this show only" subtitle look (a SubtitleStyleDto); null means the profile's own look is used.
CREATE TABLE profile_show_playback_choices (
    profile_id         BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    show_id            BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    audio_language     TEXT,
    subtitle_language  TEXT,
    style_json         TEXT,
    updated_at         TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (profile_id, show_id)
);
CREATE INDEX idx_profile_show_playback_choices_show ON profile_show_playback_choices(show_id);

-- profile_subtitle_offsets: the timing nudge for one file, in milliseconds (positive shows the subtitles later). It never changes the
-- subtitle file itself; a row of 0 is not kept.
CREATE TABLE profile_subtitle_offsets (
    profile_id  BLOB    NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id    BLOB    NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    offset_ms   INTEGER NOT NULL CHECK (offset_ms BETWEEN -120000 AND 120000),
    updated_at  TEXT    NOT NULL,       -- ISO 8601 UTC
    PRIMARY KEY (profile_id, asset_id)
);

-- profile_track_names: a person's own name for one audio or subtitle track of one file. track_key is the key the Engine serves with the
-- track ("a:1", "x:Movie.en.ac3", "s:3"). A local override only: it is never written into the file.
CREATE TABLE profile_track_names (
    profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id    BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    track_kind  TEXT NOT NULL CHECK (track_kind IN ('audio', 'subtitle')),
    track_key   TEXT NOT NULL,
    name        TEXT NOT NULL,
    updated_at  TEXT NOT NULL,          -- ISO 8601 UTC
    PRIMARY KEY (profile_id, asset_id, track_kind, track_key)
);
