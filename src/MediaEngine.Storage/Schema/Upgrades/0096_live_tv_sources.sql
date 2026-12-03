-- Live TV and recording, sources, channels and guide (spec live-tv-and-dvr WP1, WP1b, WP2). A source is a network tuner or an IPTV playlist; Live TV appears only once
-- one exists (D1). Pre-release: nothing is carried across.
--
-- A provider's playlist and guide addresses often hold a password (D11), so they are NOT in this table: they live in the encrypted secrets store (the same
-- store plugin keys use), and the row only says whether each one is an address or a file. Channel stream addresses can hold a password too, so they are kept
-- machine-encrypted in stream_url_protected and left out of a backup (a refresh fills them again).
CREATE TABLE live_tv_sources (
    id                       BLOB PRIMARY KEY,
    kind                     TEXT NOT NULL CHECK (kind IN ('network_tuner', 'iptv')),
    name                     TEXT NOT NULL,
    status                   TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'paused')),
    -- Network tuners only: what the box reported when the person confirmed it.
    device_id                TEXT NULL,
    device_model             TEXT NULL,
    device_address           TEXT NULL,
    tuner_count              INTEGER NOT NULL DEFAULT 0,
    -- How many streams this source allows at once (D12). A tuner starts at its tuner count; a provider at 1.
    max_streams              INTEGER NOT NULL DEFAULT 1 CHECK (max_streams >= 1),
    -- Whether the playlist and the optional guide are an address or a file on this computer. The location itself is in the secrets store.
    playlist_location_kind   TEXT NULL CHECK (playlist_location_kind IS NULL OR playlist_location_kind IN ('address', 'file')),
    guide_location_kind      TEXT NULL CHECK (guide_location_kind IS NULL OR guide_location_kind IN ('address', 'file')),
    -- Minutes between scheduled refreshes; 0 means only when the person asks.
    refresh_interval_minutes INTEGER NOT NULL DEFAULT 0 CHECK (refresh_interval_minutes >= 0),
    next_refresh_at          TEXT NULL,
    last_refresh_at          TEXT NULL,
    last_good_refresh_at     TEXT NULL,
    last_refresh_ok          INTEGER NULL,
    last_refresh_note        TEXT NULL,
    guide_last_import_at     TEXT NULL,
    created_at               TEXT NOT NULL,
    updated_at               TEXT NOT NULL
);

CREATE UNIQUE INDEX idx_live_tv_sources_device ON live_tv_sources(device_id) WHERE device_id IS NOT NULL;
CREATE INDEX idx_live_tv_sources_next_refresh ON live_tv_sources(next_refresh_at) WHERE refresh_interval_minutes > 0;

-- The groups of an IPTV playlist (D11). On a big playlist every new group starts hidden; only ticked groups reach the channel list and the guide.
CREATE TABLE live_tv_source_groups (
    source_id     BLOB NOT NULL REFERENCES live_tv_sources(id) ON DELETE CASCADE,
    name          TEXT NOT NULL,
    channel_count INTEGER NOT NULL DEFAULT 0,
    is_enabled    INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (source_id, name)
);

CREATE TABLE live_tv_channels (
    id                   BLOB PRIMARY KEY,
    source_id            BLOB NOT NULL REFERENCES live_tv_sources(id) ON DELETE CASCADE,
    -- Stable across refreshes: the provider's own channel id, else the name and group, so a rename or a hidden channel survives a refresh.
    source_channel_key   TEXT NOT NULL,
    provider_channel_id  TEXT NULL,
    guide_number         TEXT NULL,
    original_name        TEXT NOT NULL,
    user_name            TEXT NULL,
    group_name           TEXT NULL,
    sort_order           INTEGER NOT NULL,
    is_hidden            INTEGER NOT NULL DEFAULT 0,
    stream_url_protected TEXT NULL,
    -- Which XMLTV channel supplies this channel's guide, and how it was found: 'id' (the playlist's channel id), 'name', 'unmatched' (a guide exists, nothing matched) or 'none'.
    guide_channel_id     TEXT NULL,
    guide_match          TEXT NOT NULL DEFAULT 'none' CHECK (guide_match IN ('none', 'id', 'name', 'unmatched')),
    -- Set when a refresh no longer lists the channel; it is hidden at once and removed after a retention period, so a provider hiccup never loses a rename.
    missing_since        TEXT NULL,
    created_at           TEXT NOT NULL,
    updated_at           TEXT NOT NULL,
    UNIQUE (source_id, source_channel_key)
);

CREATE INDEX idx_live_tv_channels_source_order ON live_tv_channels(source_id, sort_order);
CREATE INDEX idx_live_tv_channels_source_group ON live_tv_channels(source_id, group_name);

-- The guide, a rolling window (WP2). Rebuilt from the tuner and the XMLTV file, so a backup never keeps it.
CREATE TABLE live_tv_guide_entries (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    channel_id     BLOB NOT NULL REFERENCES live_tv_channels(id) ON DELETE CASCADE,
    source_id      BLOB NOT NULL REFERENCES live_tv_sources(id) ON DELETE CASCADE,
    origin         TEXT NOT NULL CHECK (origin IN ('tuner', 'xmltv')),
    starts_at      TEXT NOT NULL,
    ends_at        TEXT NOT NULL,
    title          TEXT NOT NULL,
    subtitle       TEXT NULL,
    description    TEXT NULL,
    category       TEXT NULL,
    content_rating TEXT NULL,
    season_number  INTEGER NULL,
    episode_number INTEGER NULL,
    UNIQUE (channel_id, origin, starts_at)
);

CREATE INDEX idx_live_tv_guide_channel_time ON live_tv_guide_entries(channel_id, starts_at);
CREATE INDEX idx_live_tv_guide_source_origin ON live_tv_guide_entries(source_id, origin);
CREATE INDEX idx_live_tv_guide_ends ON live_tv_guide_entries(ends_at);
