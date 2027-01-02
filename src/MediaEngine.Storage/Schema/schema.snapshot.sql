-- GENERATED FILE: do not edit.
-- The complete Tuvima data structure after every upgrade step in Schema/Upgrades/ (latest step: 0151 audiobook_headings).
-- Change the structure by adding a numbered upgrade step, then refresh this file:
--   pwsh -File tools/Update-SchemaSnapshot.ps1

CREATE TABLE account_credentials (
    id                   BLOB NOT NULL PRIMARY KEY,
    account_id           BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    credential_kind      TEXT NOT NULL CHECK (credential_kind = 'Password'),
    secret_hash          TEXT NOT NULL,
    hash_scheme          TEXT NOT NULL,
    hash_version         INTEGER NOT NULL,
    security_stamp       TEXT NOT NULL,
    failed_attempt_count INTEGER NOT NULL DEFAULT 0,
    locked_until         TEXT,
    created_at           TEXT NOT NULL,
    updated_at           TEXT NOT NULL,
    last_used_at         TEXT,
    UNIQUE(account_id, credential_kind)
);

CREATE TABLE account_external_logins (
    id            BLOB NOT NULL PRIMARY KEY,
    account_id    BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    provider      TEXT NOT NULL,
    issuer        TEXT NOT NULL,
    subject       TEXT NOT NULL,
    email         TEXT,
    display_name  TEXT,
    linked_at     TEXT NOT NULL,
    last_login_at TEXT, linked_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    UNIQUE(provider, issuer, subject)
);

CREATE TABLE account_invitations (
    id          BLOB NOT NULL PRIMARY KEY,
    account_id  BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    token_hash  TEXT NOT NULL UNIQUE,
    created_at  TEXT NOT NULL,
    expires_at  TEXT NOT NULL,
    consumed_at TEXT
);

CREATE TABLE account_notice_dismissals (
    account_id   BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    notice_key   TEXT NOT NULL,   -- a known reminder, for example secure-account
    dismissed_at TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (account_id, notice_key)
);

CREATE TABLE account_passkeys (
    credential_id BLOB NOT NULL PRIMARY KEY,
    account_id    BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    name          TEXT NOT NULL,
    data_json     TEXT NOT NULL,
    created_at    TEXT NOT NULL,
    last_used_at  TEXT
);

CREATE TABLE account_two_step (
    account_id      BLOB NOT NULL PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    secret_protected TEXT NOT NULL,
    created_at      TEXT NOT NULL,
    enabled_at      TEXT,
    last_used_step  INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE "accounts" (
    id               BLOB NOT NULL PRIMARY KEY,
    sign_in_name     TEXT NOT NULL CHECK (length(trim(sign_in_name)) > 0),
    normalized_sign_in_name TEXT NOT NULL CHECK (length(trim(normalized_sign_in_name)) > 0),
    is_enabled       INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
    authorization_version INTEGER NOT NULL DEFAULT 1 CHECK (authorization_version > 0),
    created_at       TEXT NOT NULL,
    updated_at       TEXT NOT NULL,
    this_computer_only INTEGER NOT NULL DEFAULT 0 CHECK (this_computer_only IN (0, 1)),
    must_change_password INTEGER NOT NULL DEFAULT 0 CHECK (must_change_password IN (0, 1)),
    temporary_password_expires_at TEXT,
    profile_id       BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE
);

CREATE TABLE activity_run_items (
    id            BLOB NOT NULL PRIMARY KEY,
    run_id        BLOB NOT NULL REFERENCES activity_runs(id) ON DELETE CASCADE,
    work_id       BLOB,                          -- the Work that was added (null for a removed file)
    asset_id      BLOB,
    media_type    TEXT NOT NULL DEFAULT '',      -- Movies, TV, Music, Books, Audiobooks, Comics, Videos
    title         TEXT NOT NULL,
    group_key     TEXT NOT NULL,                 -- the stacking rule (D12): one tile per show, album, folder or title
    group_title   TEXT NOT NULL,
    group_work_id BLOB,                          -- the show or album a tile opens, when there is one
    created_at    TEXT NOT NULL
, size_bytes INTEGER NOT NULL DEFAULT 0);

CREATE TABLE activity_runs (
    id               BLOB NOT NULL PRIMARY KEY,
    library_id       TEXT NOT NULL,              -- the configured library's id, lowercase with dashes
    kind             TEXT NOT NULL CHECK (kind IN ('added', 'updated', 'fixed', 'removed')),
    status           TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'completed', 'failed')),
    is_first_run     INTEGER NOT NULL DEFAULT 0, -- the library's first run: its initial load never marks anything New
    started_at       TEXT NOT NULL,              -- ISO 8601 UTC
    last_activity_at TEXT NOT NULL,              -- when the newest item joined; a run closes after 5 quiet minutes
    ended_at         TEXT,                       -- set when the run completes; the true end is the last item
    item_count       INTEGER NOT NULL DEFAULT 0
, scan_id BLOB, interrupted INTEGER NOT NULL DEFAULT 0);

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

CREATE TABLE adaptive_hls_packages (
    id              BLOB NOT NULL PRIMARY KEY,
    asset_id        BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_hash     TEXT NOT NULL,
    profile_key     TEXT NOT NULL,
    status          TEXT NOT NULL CHECK(status IN ('preparing', 'ready', 'failed', 'deleting')),
    root_path       TEXT NOT NULL,
    total_bytes     INTEGER NOT NULL DEFAULT 0,
    created_at      TEXT NOT NULL,
    last_accessed   TEXT NOT NULL,
    completed_at    TEXT,
    last_error      TEXT,
    UNIQUE(asset_id, source_hash, profile_key)
);

CREATE TABLE ai_cloud_accounts (
    account TEXT PRIMARY KEY NOT NULL,
    owner TEXT NOT NULL,
    provider TEXT NOT NULL,
    generation INTEGER NOT NULL,
    encrypted TEXT NOT NULL,
    verified_until INTEGER NOT NULL DEFAULT 0,
    UNIQUE (owner,provider)
);

CREATE TABLE ai_cloud_charges (
    attempt TEXT PRIMARY KEY NOT NULL,
    owner TEXT NOT NULL,
    account TEXT NOT NULL,
    provider TEXT NOT NULL,
    model TEXT NOT NULL,
    tariff TEXT NOT NULL,
    task TEXT NOT NULL,
    started INTEGER NOT NULL,
    tokens INTEGER NOT NULL,
    micros INTEGER NOT NULL,
    ceiling INTEGER NOT NULL,
    status TEXT NOT NULL,
    summary TEXT,
    batch TEXT
);

CREATE TABLE ai_cloud_payers (
    owner TEXT PRIMARY KEY NOT NULL,
    revision INTEGER NOT NULL DEFAULT 0,
    limits TEXT NOT NULL DEFAULT '{}',
    selected TEXT
);

CREATE TABLE ai_companion_preferences (
    profile_id BLOB PRIMARY KEY NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    revision INTEGER NOT NULL,
    choice TEXT NOT NULL DEFAULT 'off',
    confirm_cloud INTEGER NOT NULL DEFAULT 1,
    binding TEXT,
    funded INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE ai_feature_artifacts (
    entity_id             BLOB NOT NULL,
    feature_key           TEXT NOT NULL,
    source_provider_id    BLOB NOT NULL,
    status                TEXT NOT NULL
        CHECK (status IN ('Published', 'ReviewRequired', 'Protected', 'InsufficientData', 'RetryPending', 'Poisoned')),
    confidence            REAL,
    model_id              TEXT,
    prompt_version        TEXT,
    input_fingerprint     TEXT,
    output_fingerprint    TEXT,
    attempts              INTEGER NOT NULL DEFAULT 0,
    last_outcome_category TEXT,
    next_retry_at         TEXT,
    last_error            TEXT,
    outcome_reason        TEXT,
    published_fields_json TEXT NOT NULL DEFAULT '[]',
    protected_fields_json TEXT NOT NULL DEFAULT '[]',
    published_values_json TEXT NOT NULL DEFAULT '{}',
    updated_at            TEXT NOT NULL,
    PRIMARY KEY (entity_id, feature_key)
);

CREATE TABLE ai_mood_attempts (
    fingerprint TEXT PRIMARY KEY NOT NULL,
    service_id BLOB NOT NULL,
    started INTEGER NOT NULL,
    outcome TEXT NOT NULL,
    duration_ms INTEGER NOT NULL DEFAULT 0,
    source_claim BLOB NOT NULL,
    model TEXT NOT NULL
, task TEXT NOT NULL DEFAULT 'mood', result TEXT);

CREATE TABLE ai_routing (
    singleton INTEGER PRIMARY KEY CHECK (singleton=1),
    revision INTEGER NOT NULL DEFAULT 0,
    library_default TEXT NOT NULL DEFAULT 'none',
    mood_choice TEXT NOT NULL DEFAULT 'builtin',
    analysis_local INTEGER NOT NULL DEFAULT 1,
    route_revision INTEGER NOT NULL DEFAULT 0,
    since_utc TEXT NOT NULL DEFAULT '',
    cursor_id BLOB
, task_routes TEXT NOT NULL DEFAULT '{}');

CREATE TABLE ai_service_access (
    service_id BLOB PRIMARY KEY NOT NULL REFERENCES ai_services(id) ON DELETE CASCADE,
    protected_key TEXT,
    expires INTEGER NOT NULL
);

CREATE TABLE ai_services (
    id BLOB PRIMARY KEY NOT NULL,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE,
    origin TEXT NOT NULL,
    direct INTEGER NOT NULL DEFAULT 0,
    model TEXT NOT NULL
);

CREATE TABLE ai_usage_records (
    id           BLOB    NOT NULL PRIMARY KEY,
    started_at   TEXT    NOT NULL,   -- ISO 8601 UTC; when the request reached the engine room
    caller_kind  TEXT    NOT NULL,   -- person | ingestion | library_background | plugin
    caller_id    TEXT    NOT NULL,   -- stable key: a feature key such as smart_labeling, or the plugin manifest id
    ability      TEXT    NOT NULL,   -- write_text_quick | write_text_careful | write_text_long | extract_structured | classify | read_text_from_image | ...
    engine       TEXT    NOT NULL,   -- text_model | tesseract | none
    wait_ms      INTEGER NOT NULL,   -- time spent waiting in the queue
    duration_ms  INTEGER NOT NULL,   -- time spent running once it had a turn
    outcome      TEXT    NOT NULL,   -- succeeded | failed | unavailable | refused_over_budget | cancelled | timed_out
    message      TEXT    NULL        -- plain-English result or reason; never the prompt or the text read
);

CREATE TABLE application_client_bindings (
    application_id BLOB NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
    client_id TEXT NOT NULL PRIMARY KEY COLLATE BINARY,
    created_at TEXT NOT NULL
);

CREATE TABLE application_credentials (
    id BLOB NOT NULL PRIMARY KEY,
    application_id BLOB NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    credential_hash TEXT NOT NULL UNIQUE,
    hash_scheme TEXT NOT NULL,
    created_at TEXT NOT NULL,
    expires_at TEXT,
    last_used_at TEXT,
    revoked_at TEXT
);

CREATE TABLE application_events (
    sequence INTEGER PRIMARY KEY AUTOINCREMENT,
    event_id BLOB NOT NULL UNIQUE,
    event_type TEXT NOT NULL,
    version INTEGER NOT NULL CHECK(version > 0),
    occurred_at TEXT NOT NULL,
    server_id TEXT NOT NULL,
    subject_type TEXT NOT NULL,
    subject_id TEXT NOT NULL,
    library_id BLOB,
    profile_id BLOB,
    feature_id TEXT CHECK(feature_id IS NULL OR feature_id IN ('read', 'watch', 'listen')),
    payload_json TEXT NOT NULL CHECK(length(CAST(payload_json AS BLOB)) <= 65536)
);

CREATE TABLE application_permission_grants (
    application_id BLOB NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
    permission_id TEXT NOT NULL,
    granted_at TEXT NOT NULL,
    PRIMARY KEY (application_id, permission_id)
);

CREATE TABLE application_webhook_attempts (
    id             BLOB NOT NULL PRIMARY KEY,
    webhook_id     BLOB NOT NULL REFERENCES application_webhooks(id) ON DELETE CASCADE,
    delivery_id    BLOB NOT NULL,      -- the delivery row this attempt belongs to (may be pruned before the attempt is)
    event_id       BLOB NOT NULL,
    event_type     TEXT NOT NULL,      -- for example ingestion.completed, or webhook.test for a test send
    attempt_number INTEGER NOT NULL,   -- 1 for the first try of a delivery
    attempted_at   TEXT NOT NULL,      -- ISO 8601 UTC
    delivered      INTEGER NOT NULL,   -- 1 when the receiver accepted it
    result         TEXT NOT NULL,      -- short plain text; never a response body
    http_status    INTEGER NULL,       -- the receiver's HTTP status code, when it answered
    duration_ms    INTEGER NOT NULL,
    is_test        INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE application_webhook_deliveries (
    id BLOB PRIMARY KEY,
    webhook_id BLOB NOT NULL REFERENCES application_webhooks(id) ON DELETE CASCADE,
    webhook_version INTEGER NOT NULL,
    event_id BLOB NOT NULL,
    event_sequence INTEGER NOT NULL,
    event_json TEXT NOT NULL CHECK(length(CAST(event_json AS BLOB)) <= 70000),
    status TEXT NOT NULL DEFAULT 'pending',
    attempt_count INTEGER NOT NULL DEFAULT 0,
    next_attempt_at TEXT NOT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE(webhook_id,event_id)
);

CREATE TABLE application_webhooks (
    id BLOB PRIMARY KEY,
    application_id BLOB NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
    url TEXT NOT NULL,
    event_types_json TEXT NOT NULL,
    allow_local_network INTEGER NOT NULL DEFAULT 0,
    is_enabled INTEGER NOT NULL DEFAULT 1,
    secret_ciphertext TEXT NOT NULL,
    version INTEGER NOT NULL DEFAULT 1,
    last_event_sequence INTEGER NOT NULL DEFAULT 0,
    last_status TEXT NOT NULL DEFAULT 'Waiting for events',
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    last_attempt_at TEXT,
    last_success_at TEXT
);

CREATE TABLE applications (
    id BLOB NOT NULL PRIMARY KEY,
    name TEXT NOT NULL,
    description TEXT,
    application_type TEXT NOT NULL CHECK (application_type IN ('UserClient','ServerIntegration','Automation','Other')),
    is_enabled INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
    is_administrator INTEGER NOT NULL DEFAULT 0 CHECK (is_administrator IN (0, 1)),
    authorization_version INTEGER NOT NULL DEFAULT 1 CHECK (authorization_version > 0),
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    last_used_at TEXT
);

CREATE TABLE approval_records (
    id                          BLOB NOT NULL PRIMARY KEY,
    item_kind                   TEXT NOT NULL,   -- plugin | ai_feature | application | application_credential | webhook
    item_id                     TEXT NOT NULL,   -- plugin id, AI feature key, credential id, application id or webhook id
    statement_hash              TEXT NOT NULL,   -- SHA-256, lower-case hex, of the canonical statement
    statement_json              TEXT NOT NULL,   -- the statement as shown (title, can-do lines, data out, notes); never a secret value
    approved_by_account_id      BLOB NULL,       -- the account that confirmed; NULL when an application confirmed
    approved_by_profile_id      BLOB NULL,       -- the profile that was active when a person confirmed
    approved_by_application_id  BLOB NULL,       -- the application that confirmed; NULL when a person confirmed
    approved_by_name            TEXT NOT NULL,   -- profile display name (or application name) at the time
    approved_at                 TEXT NOT NULL    -- ISO 8601 UTC
);

CREATE TABLE artwork_asset_context (
    artwork_asset_id    BLOB NOT NULL REFERENCES artwork_assets(id) ON DELETE CASCADE,
    entity_id           BLOB NOT NULL,
    entity_type         TEXT NOT NULL,
    entity_label        TEXT NOT NULL,
    media_type          TEXT,
    year                TEXT,
    role                TEXT,
    provider            TEXT,
    canonical_id        TEXT,
    search_text         TEXT NOT NULL,
    created_at          TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_at          TEXT,
    PRIMARY KEY(artwork_asset_id, entity_id, entity_type, role)
);

CREATE TABLE artwork_assets (
    id                  BLOB NOT NULL PRIMARY KEY,
    content_hash        TEXT NOT NULL UNIQUE,
    original_path       TEXT,
    small_path          TEXT,
    medium_path         TEXT,
    large_path          TEXT,
    width_px            INTEGER,
    height_px           INTEGER,
    aspect_class        TEXT NOT NULL DEFAULT 'UnsupportedRect',
    primary_hex         TEXT,
    secondary_hex       TEXT,
    accent_hex          TEXT,
    source_provider     TEXT,
    source_url          TEXT,
    provider_reference  TEXT,
    perceptual_hash     INTEGER,
    created_at          TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_at          TEXT
);

CREATE TABLE artwork_hidden_logos (
    entity_id BLOB NOT NULL PRIMARY KEY
);

CREATE TABLE audiobook_bookmarks (
    id                     BLOB NOT NULL PRIMARY KEY,
    profile_id             BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id                BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id               BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    chapter_index          INTEGER,
    chapter_title          TEXT,
    position_seconds       REAL NOT NULL DEFAULT 0.0,
    duration_seconds       REAL,
    label                  TEXT,
    note                   TEXT,
    created_at             TEXT NOT NULL
, description TEXT, is_global INTEGER NOT NULL DEFAULT 0 CHECK (is_global IN (0, 1)), end_seconds REAL CHECK (end_seconds IS NULL OR end_seconds > position_seconds), position_kind TEXT NOT NULL DEFAULT 'time' CHECK (position_kind IN ('time', 'text', 'page')), locator TEXT, story_audio_id BLOB, notebook TEXT, notebook_hash TEXT);

CREATE TABLE audiobook_chapter_title_overrides (
    work_id                BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id               BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    chapter_index          INTEGER NOT NULL,
    title                  TEXT NOT NULL,
    title_source           TEXT NOT NULL,
    updated_at             TEXT NOT NULL,
    PRIMARY KEY (asset_id, chapter_index)
);

CREATE TABLE audiobook_headings (
    audio_id BLOB PRIMARY KEY NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    content_hash TEXT NOT NULL,
    book_id BLOB,
    next_marker INTEGER NOT NULL DEFAULT 0,
    titles_json TEXT NOT NULL DEFAULT '[]',
    retry_after INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY(book_id, audio_id) REFERENCES reading_sync_pairs(book_id, audio_id) ON DELETE CASCADE
);

CREATE TABLE audiobook_listen_active_segments (
    profile_id             BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    work_id                BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id               BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    queue_item_id          BLOB,
    title                  TEXT NOT NULL,
    chapter_title          TEXT,
    chapter_index          INTEGER,
    started_at             TEXT NOT NULL,
    started_position_seconds REAL NOT NULL DEFAULT 0.0,
    last_position_seconds  REAL NOT NULL DEFAULT 0.0,
    duration_seconds       REAL,
    device_id              TEXT NOT NULL,
    client                 TEXT NOT NULL,
    last_heartbeat_at      TEXT NOT NULL
);

CREATE TABLE audiobook_listen_history (
    id                     BLOB NOT NULL PRIMARY KEY,
    profile_id             BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id                BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id               BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    title                  TEXT NOT NULL,
    chapter_title          TEXT,
    chapter_index          INTEGER,
    position_seconds       REAL NOT NULL DEFAULT 0.0,
    duration_seconds       REAL,
    progress_pct           REAL NOT NULL DEFAULT 0.0,
    device_id              TEXT NOT NULL,
    client                 TEXT NOT NULL,
    started_at             TEXT NOT NULL,
    ended_at               TEXT NOT NULL
);

CREATE TABLE auth_sessions (
    id                    BLOB NOT NULL PRIMARY KEY,
    account_id            BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    active_profile_id     BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    token_hash            TEXT NOT NULL UNIQUE,
    device_id             TEXT NOT NULL,
    device_name           TEXT NOT NULL,
    client                TEXT NOT NULL,
    authentication_method TEXT NOT NULL,
    issued_ingress        TEXT NOT NULL DEFAULT 'home_network',
    security_stamp        TEXT NOT NULL,
    created_at            TEXT NOT NULL,
    last_seen_at          TEXT NOT NULL,
    expires_at            TEXT NOT NULL,
    authenticated_at      TEXT,
    revoked_at            TEXT,
    revoked_reason        TEXT,
    profile_pending       INTEGER NOT NULL DEFAULT 0
, first_used_at TEXT);

CREATE TABLE authorization_audit_events (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    event_type TEXT NOT NULL,
    occurred_at TEXT NOT NULL,
    actor_account_id BLOB REFERENCES accounts(id) ON DELETE SET NULL,
    actor_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    actor_application_id BLOB REFERENCES applications(id) ON DELETE SET NULL,
    subject_type TEXT NOT NULL,
    subject_id TEXT NOT NULL,
    changes_json TEXT NOT NULL
);

CREATE TABLE backup_copies (
    id              TEXT    NOT NULL PRIMARY KEY,   -- GUID
    destination_id  TEXT    NOT NULL,
    remote_name     TEXT    NOT NULL,               -- the file name at the destination
    size_bytes      INTEGER NOT NULL,
    sha256          TEXT    NOT NULL,               -- of the bytes sent (the encrypted file)
    state           TEXT    NOT NULL,               -- sent, verified, failed or deleted
    verified_at     TEXT,                           -- ISO 8601 UTC; set when the copy was read back and matched
    last_error      TEXT,                           -- plain words, never a secret
    created_at      TEXT    NOT NULL                -- ISO 8601 UTC
);

CREATE TABLE backup_restores (
    id                BLOB NOT NULL PRIMARY KEY,
    restored_at       TEXT NOT NULL,
    backup_file_name  TEXT NOT NULL,
    backup_created_at TEXT,
    applied_rows      INTEGER NOT NULL,
    waiting_rows      INTEGER NOT NULL,
    attached_rows     INTEGER NOT NULL DEFAULT 0,
    purged_rows       INTEGER NOT NULL DEFAULT 0,
    yielded_rows      INTEGER NOT NULL DEFAULT 0
, fixes_applied   INTEGER NOT NULL DEFAULT 0, fixes_to_review INTEGER NOT NULL DEFAULT 0, fixes_kept_current INTEGER NOT NULL DEFAULT 0);

CREATE TABLE backup_settings (
    setting_key  TEXT NOT NULL PRIMARY KEY,
    value_json   TEXT NOT NULL,
    updated_at   TEXT NOT NULL
);

CREATE TABLE bookmark_definitive_sets (
    work_id  BLOB NOT NULL PRIMARY KEY REFERENCES works(id) ON DELETE CASCADE,
    made_at  TEXT NOT NULL,
    made_by  BLOB REFERENCES profiles(id) ON DELETE SET NULL
);

CREATE TABLE bridge_ids (
    id                BLOB NOT NULL PRIMARY KEY,
    entity_id         BLOB NOT NULL,
    id_type           TEXT NOT NULL,
    id_value          TEXT NOT NULL,
    wikidata_property TEXT,
    provider_id       TEXT,
    created_at        TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE(entity_id, id_type)
);

CREATE TABLE canonical_value_arrays (
    entity_id BLOB    NOT NULL,
    key       TEXT    NOT NULL,
    ordinal   INTEGER NOT NULL DEFAULT 0,
    value     TEXT    NOT NULL,
    value_qid TEXT,
    PRIMARY KEY (entity_id, key, ordinal)
);

CREATE TABLE canonical_values (
    entity_id           BLOB    NOT NULL,
    key                 TEXT    NOT NULL,
    value               TEXT    NOT NULL,
    last_scored_at      TEXT    NOT NULL,
    -- Phase B: tracks whether the scoring engine could not pick a clear winner.
    -- 1 = conflicted (runner-up within epsilon of winner); 0 = resolved.
    is_conflicted       INTEGER NOT NULL DEFAULT 0
                            CHECK (is_conflicted IN (0, 1)),
    -- Unit 4: the provider that supplied the winning claim for this field.
    -- NULL for user-locked values or rows created before this column was added.
    winning_provider_id BLOB,
    -- Unit 5: field-level review flag.  1 = needs human review (conflicted,
    -- missing expected field, or local-only source with low confidence); 0 = ok.
    needs_review        INTEGER NOT NULL DEFAULT 0
                            CHECK (needs_review IN (0, 1)),
    PRIMARY KEY (entity_id, key)
);

CREATE TABLE character_performer_links (
    person_id           BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    fictional_entity_id BLOB NOT NULL REFERENCES fictional_entities(id) ON DELETE CASCADE,
    work_qid            TEXT, character_image_path TEXT,
    PRIMARY KEY (person_id, fictional_entity_id, work_qid)
);

CREATE TABLE character_portraits (
    id                  BLOB PRIMARY KEY,
    person_id           BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    fictional_entity_id BLOB NOT NULL REFERENCES fictional_entities(id) ON DELETE CASCADE,
    image_url           TEXT,
    local_image_path    TEXT,
    source_provider     TEXT,
    is_default          INTEGER NOT NULL DEFAULT 0,
    created_at          TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at          TEXT
);

CREATE TABLE client_devices (
    id                BLOB NOT NULL PRIMARY KEY,
    application_id    BLOB NOT NULL REFERENCES applications(id) ON DELETE RESTRICT,
    account_id        BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    profile_id        BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    device_name       TEXT NOT NULL,
    device_class      TEXT NOT NULL CHECK (device_class IN ('web','mobile','television','automotive')),
    client_id         TEXT NOT NULL,
    client_name       TEXT NOT NULL,
    client_version    TEXT NOT NULL,
    scopes            TEXT NOT NULL,
    capabilities_json TEXT NOT NULL DEFAULT '{}',
    created_at        TEXT NOT NULL,
    last_seen_at      TEXT NOT NULL,
    revoked_at        TEXT,
    revoked_reason    TEXT,
    backup_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL
, paired_with_tuvima_id INTEGER NOT NULL DEFAULT 0 CHECK (paired_with_tuvima_id IN (0, 1)), backup_revision INTEGER NOT NULL DEFAULT 0, backup_confirmed INTEGER NOT NULL DEFAULT 0, backup_last_verified_at TEXT, backup_started_at TEXT, backup_queue_json TEXT, enriched_epub INTEGER NOT NULL DEFAULT 0 CHECK(enriched_epub IN (0,1)), reader_next INTEGER NOT NULL DEFAULT 0 CHECK(reader_next IN (0,1)), reader_catalog_at TEXT, reader_progress_at TEXT);

CREATE TABLE client_tokens (
    id              BLOB NOT NULL PRIMARY KEY,
    application_id  BLOB NOT NULL REFERENCES applications(id) ON DELETE RESTRICT,
    account_id      BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    device_id       BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id      BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    token_family_id BLOB NOT NULL,
    token_kind      TEXT NOT NULL CHECK (token_kind IN ('access','refresh')),
    token_hash      TEXT NOT NULL UNIQUE,
    scopes          TEXT NOT NULL,
    account_authorization_version INTEGER NOT NULL,
    grant_authorization_version INTEGER NOT NULL,
    application_authorization_version INTEGER NOT NULL,
    generation      INTEGER NOT NULL DEFAULT 0,
    created_at      TEXT NOT NULL,
    expires_at      TEXT NOT NULL,
    consumed_at     TEXT,
    revoked_at      TEXT,
    revoked_reason  TEXT
);

CREATE TABLE collection_items (
    id                BLOB NOT NULL PRIMARY KEY,  -- UUID
    collection_id            BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    work_id           BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    sort_order        INTEGER NOT NULL DEFAULT 0,
    progress_state    TEXT NOT NULL DEFAULT 'not_started'
                          CHECK (progress_state IN ('not_started','in_progress','completed')),
    progress_position TEXT,
    added_at          TEXT NOT NULL DEFAULT (datetime('now'))
, added_by TEXT NOT NULL DEFAULT 'hand' CHECK (added_by IN ('hand', 'list')));

CREATE TABLE collection_list_entries (
    id              BLOB NOT NULL PRIMARY KEY,
    collection_id   BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    position        INTEGER NOT NULL CHECK (position >= 1),
    title           TEXT NOT NULL,
    year            INTEGER,
    creator         TEXT,
    shelf           TEXT,
    ids_json        TEXT NOT NULL DEFAULT '{}' CHECK (json_valid(ids_json)),
    media_types     TEXT,
    entry_key       TEXT NOT NULL,
    status          TEXT NOT NULL CHECK (status IN ('matched', 'unmatched', 'ignored', 'hand_fixed')),
    matched_work_id BLOB REFERENCES works(id) ON DELETE SET NULL,
    match_basis     TEXT,
    on_list         INTEGER NOT NULL DEFAULT 1 CHECK (on_list IN (0, 1))
);

CREATE TABLE collection_list_sources (
    collection_id     BLOB NOT NULL PRIMARY KEY REFERENCES collections(id) ON DELETE CASCADE,
    source_kind       TEXT NOT NULL,
    source_label      TEXT NOT NULL,
    source_name       TEXT NOT NULL DEFAULT '',
    source_address    TEXT,
    shelf             TEXT,
    order_by          TEXT NOT NULL DEFAULT 'list' CHECK (order_by IN ('list', 'release', 'title')),
    refresh           TEXT NOT NULL DEFAULT 'never' CHECK (refresh IN ('never', 'daily', 'weekly')),
    sync_mode         TEXT NOT NULL DEFAULT 'follow' CHECK (sync_mode IN ('follow', 'keep')),
    last_refreshed_at TEXT,
    next_refresh_at   TEXT,
    entry_count       INTEGER NOT NULL DEFAULT 0,
    matched_count     INTEGER NOT NULL DEFAULT 0,
    unmatched_count   INTEGER NOT NULL DEFAULT 0,
    created_at        TEXT NOT NULL,
    updated_at        TEXT NOT NULL
, connection_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL);

CREATE TABLE collection_placements (
    id            BLOB PRIMARY KEY,
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    location      TEXT NOT NULL,
    position      INTEGER NOT NULL DEFAULT 0,
    display_limit INTEGER NOT NULL DEFAULT 0,
    display_mode  TEXT NOT NULL DEFAULT 'swimlane',
    is_visible    INTEGER NOT NULL DEFAULT 1,
    created_at    TEXT NOT NULL DEFAULT (datetime('now'))
, profile_id BLOB REFERENCES profiles(id) ON DELETE CASCADE);

CREATE TABLE collection_presentation (
    identity_key TEXT NOT NULL PRIMARY KEY,
    display_name TEXT,
    hidden INTEGER NOT NULL DEFAULT 0 CHECK (hidden IN (0, 1))
);

CREATE TABLE collection_profile_audience (
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    created_at    TEXT NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY(collection_id, profile_id)
);

CREATE TABLE collection_relationships (
    id            BLOB NOT NULL PRIMARY KEY,
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    rel_type      TEXT NOT NULL,
    rel_qid       TEXT NOT NULL,
    rel_label     TEXT,
    confidence    REAL NOT NULL DEFAULT 0.9,
    discovered_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE collection_view_sources (
    id                  BLOB NOT NULL PRIMARY KEY,
    collection_id       BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    owner_profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    source_kind         TEXT NOT NULL CHECK (source_kind IN ('gallery', 'smart_rule')),
    gallery_id          BLOB REFERENCES view_galleries(id) ON DELETE CASCADE,
    rule_version        INTEGER CHECK (rule_version IS NULL OR rule_version = 1),
    rule_json           TEXT CHECK (
                            rule_json IS NULL
                            OR CASE WHEN json_valid(rule_json)
                                    THEN json_type(rule_json) = 'object'
                                    ELSE 0 END),
    position            INTEGER NOT NULL DEFAULT 0 CHECK (position >= 0),
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL,
    CHECK ((source_kind = 'gallery'
            AND gallery_id IS NOT NULL AND rule_version IS NULL AND rule_json IS NULL)
        OR (source_kind = 'smart_rule'
            AND gallery_id IS NULL AND rule_version IS NOT NULL AND rule_json IS NOT NULL))
);

CREATE TABLE collections (
    id                BLOB NOT NULL PRIMARY KEY,  -- UUID
    universe_id       BLOB,                       -- NULLABLE: cross-hub grouping
    parent_collection_id     BLOB REFERENCES collections(id) ON DELETE SET NULL,  -- franchise parent
    display_name      TEXT,                       -- Phase 7: human-readable hub name
    display_overrides_json TEXT,
    collection_type          TEXT NOT NULL DEFAULT 'Universe',
    description       TEXT,
    icon_name         TEXT,
    scope             TEXT NOT NULL DEFAULT 'library',
    profile_id        BLOB REFERENCES profiles(id) ON DELETE CASCADE,
    membership_mode   TEXT NOT NULL DEFAULT 'Smart' CHECK(membership_mode IN ('Manual','Smart')),
    primary_area      TEXT NOT NULL DEFAULT 'Mixed' CHECK(primary_area IN ('Read','Watch','Listen','Mixed')),
    owner_kind        TEXT NOT NULL DEFAULT 'Library' CHECK(owner_kind IN ('Profile','Library')),
    audience          TEXT NOT NULL DEFAULT 'Everyone' CHECK(audience IN ('Private','SelectedProfiles','Everyone')),
    is_enabled        INTEGER NOT NULL DEFAULT 1,
    is_featured       INTEGER NOT NULL DEFAULT 0,
    min_items         INTEGER NOT NULL DEFAULT 0,
    rule_json         TEXT,
    refresh_schedule  TEXT,
    last_refreshed_at TEXT,
    modified_at       TEXT,
    wikidata_qid      TEXT,
    universe_status   TEXT NOT NULL DEFAULT 'Unknown',
    created_at        TEXT NOT NULL DEFAULT (datetime('now'))
, resolution TEXT NOT NULL DEFAULT 'query', rule_hash TEXT, group_by_field TEXT, match_mode TEXT NOT NULL DEFAULT 'all', sort_field TEXT, sort_direction TEXT NOT NULL DEFAULT 'desc', secondary_sort_field TEXT, secondary_sort_direction TEXT, cover_artwork_path TEXT, cover_artwork_mime_type TEXT, background_artwork_path TEXT, background_artwork_mime_type TEXT, banner_artwork_path TEXT, banner_artwork_mime_type TEXT, logo_artwork_path TEXT, logo_artwork_mime_type TEXT, media_type TEXT, universe_qid TEXT REFERENCES narrative_roots(qid) ON DELETE SET NULL, max_items INTEGER CHECK (max_items IS NULL OR max_items >= 1), season_from TEXT CHECK (season_from IS NULL OR season_from GLOB '[0-1][0-9]-[0-3][0-9]'), season_to TEXT CHECK (season_to IS NULL OR season_to GLOB '[0-1][0-9]-[0-3][0-9]'), positions_json TEXT);

CREATE TABLE companion_sessions (
    profile_id              BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    companion_device_id     TEXT NOT NULL,
    mode                    TEXT NOT NULL CHECK (mode IN ('follow','manual')),
    followed_device_id      TEXT,
    manual_work_id          BLOB REFERENCES works(id) ON DELETE CASCADE,
    manual_chapter_index    INTEGER CHECK (manual_chapter_index IS NULL OR manual_chapter_index >= 0),
    manual_position_seconds REAL CHECK (manual_position_seconds IS NULL OR manual_position_seconds >= 0),
    updated_at              TEXT NOT NULL,
    PRIMARY KEY (profile_id, companion_device_id),
    CHECK ((mode = 'follow' AND followed_device_id IS NOT NULL AND manual_work_id IS NULL)
        OR (mode = 'manual' AND manual_work_id IS NOT NULL AND followed_device_id IS NULL))
);

CREATE TABLE consumption_history (
    id BLOB PRIMARY KEY,
    profile_id BLOB NOT NULL,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    session_key TEXT NOT NULL,
    experience TEXT NOT NULL,
    started_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    progress_pct REAL NOT NULL,
    UNIQUE(profile_id, asset_id, session_key)
);

CREATE TABLE conversion_speed_measurements (
    hardware_fingerprint  TEXT NOT NULL,
    encoder               TEXT NOT NULL,
    quality               TEXT NOT NULL CHECK (quality IN ('mobile', 'high')),
    times_real_time       REAL NOT NULL,
    measured_at           TEXT NOT NULL,        -- ISO 8601 UTC
    PRIMARY KEY (hardware_fingerprint, encoder, quality)
);

CREATE TABLE data_store_upgrades (
    number         INTEGER NOT NULL PRIMARY KEY,
    name           TEXT    NOT NULL,
    fingerprint    TEXT    NOT NULL,
    applied_at     TEXT    NOT NULL,
    engine_version TEXT    NOT NULL
);

CREATE TABLE delivery_history_policy (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    keep_days INTEGER NOT NULL CHECK (keep_days IN (0, 1, 7, 30)),
    collecting_since INTEGER NOT NULL
);

CREATE TABLE delivery_intervals (
    session_id BLOB NOT NULL REFERENCES personal_activity(telemetry_session_id) ON DELETE CASCADE,
    end_ms INTEGER NOT NULL,
    start_ms INTEGER NOT NULL,
    is_start INTEGER NOT NULL,
    method TEXT NOT NULL,
    PRIMARY KEY(session_id, end_ms)
);

CREATE TABLE device_downloads (
    device_id    BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id   BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id     BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    variant_id   BLOB NOT NULL REFERENCES offline_variants(id) ON DELETE CASCADE,
    stored_bytes INTEGER NOT NULL CHECK (stored_bytes >= 0),
    stored_at    TEXT NOT NULL,
    updated_at   TEXT NOT NULL,
    PRIMARY KEY (device_id, variant_id)
);

CREATE TABLE device_pairing_requests (
    id                     BLOB NOT NULL PRIMARY KEY,
    application_id         BLOB NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
    device_code_hash       TEXT NOT NULL UNIQUE,
    user_code_hash         TEXT NOT NULL UNIQUE,
    client_id              TEXT NOT NULL,
    client_name            TEXT NOT NULL,
    client_version         TEXT NOT NULL,
    device_name            TEXT NOT NULL,
    device_class           TEXT NOT NULL CHECK (device_class IN ('web','mobile','television','automotive')),
    requested_scopes       TEXT NOT NULL,
    approved_scopes        TEXT NOT NULL DEFAULT '',
    capabilities_json      TEXT NOT NULL DEFAULT '{}',
    status                 TEXT NOT NULL DEFAULT 'pending'
                           CHECK (status IN ('pending','approved','denied','consumed','expired')),
    poll_interval_seconds  INTEGER NOT NULL DEFAULT 5,
    last_polled_at         TEXT,
    profile_id             BLOB REFERENCES profiles(id) ON DELETE CASCADE,
    account_id             BLOB REFERENCES accounts(id) ON DELETE CASCADE,
    approved_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at             TEXT NOT NULL,
    expires_at             TEXT NOT NULL,
    decided_at             TEXT,
    consumed_at            TEXT
, approved_with_tuvima_id INTEGER NOT NULL DEFAULT 0 CHECK (approved_with_tuvima_id IN (0, 1)));

CREATE TABLE device_photo_downloads (
    device_id    BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id   BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    item_id      BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    stored_bytes INTEGER NOT NULL CHECK (stored_bytes >= 0),
    stored_at    TEXT NOT NULL,
    updated_at   TEXT NOT NULL,
    PRIMARY KEY (device_id, profile_id, item_id)
);

CREATE TABLE doc_correspondents (
    id                  BLOB NOT NULL PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE COLLATE NOCASE,
    colour              TEXT,
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL
);

CREATE TABLE doc_field_choices (
    field_id            BLOB NOT NULL REFERENCES doc_field_definitions(id) ON DELETE CASCADE,
    value               TEXT NOT NULL COLLATE NOCASE,
    sort_order          INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (field_id, value)
);

CREATE TABLE doc_field_definitions (
    id                  BLOB NOT NULL PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE COLLATE NOCASE,
    kind                TEXT NOT NULL CHECK (kind IN ('text', 'number', 'date', 'money', 'bool', 'choice')),
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL
);

CREATE TABLE doc_field_values (
    item_id             BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    field_id            BLOB NOT NULL REFERENCES doc_field_definitions(id) ON DELETE CASCADE,
    text_value          TEXT,
    number_value        REAL,
    date_value          TEXT,
    bool_value          INTEGER CHECK (bool_value IS NULL OR bool_value IN (0, 1)),
    PRIMARY KEY (item_id, field_id)
);

CREATE TABLE doc_item_details (
    item_id             BLOB NOT NULL PRIMARY KEY REFERENCES local_items(id) ON DELETE CASCADE,
    document_date       TEXT,
    correspondent_id    BLOB REFERENCES doc_correspondents(id) ON DELETE SET NULL,
    doc_type_id         BLOB REFERENCES doc_types(id) ON DELETE SET NULL,
    archive_number      TEXT,
    notes               TEXT,
    filing_state        TEXT NOT NULL DEFAULT 'filed' CHECK (filing_state IN ('inbox', 'filed')),
    -- What was worked out for a document waiting in the Inbox (date, correspondent, type, tags, amount). Never applied
    -- on its own; cleared once the document is filed.
    suggestions_json    TEXT CHECK (suggestions_json IS NULL OR json_valid(suggestions_json)),
    updated_at          TEXT NOT NULL
);

CREATE TABLE doc_item_field_sources (
    item_id             BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    slot                TEXT NOT NULL CHECK (slot IN ('correspondent', 'document_type', 'field')),
    field_id            BLOB REFERENCES doc_field_definitions(id) ON DELETE CASCADE,
    set_by              TEXT NOT NULL CHECK (set_by IN ('person', 'rule')),
    CHECK ((slot = 'field' AND field_id IS NOT NULL) OR (slot <> 'field' AND field_id IS NULL))
);

CREATE TABLE doc_rule_actions (
    rule_id             BLOB NOT NULL REFERENCES doc_rules(id) ON DELETE CASCADE,
    position            INTEGER NOT NULL,
    kind                TEXT NOT NULL CHECK (kind IN ('add_tag', 'set_correspondent', 'set_document_type', 'set_field')),
    ref_id              BLOB,
    text_value          TEXT,
    PRIMARY KEY (rule_id, position)
);

CREATE TABLE doc_rule_conditions (
    rule_id             BLOB NOT NULL REFERENCES doc_rules(id) ON DELETE CASCADE,
    position            INTEGER NOT NULL,
    kind                TEXT NOT NULL
                            CHECK (kind IN ('text_contains', 'filename_contains', 'folder_contains', 'source', 'file_kind')),
    value               TEXT NOT NULL,
    PRIMARY KEY (rule_id, position)
);

CREATE TABLE doc_rules (
    id                  BLOB NOT NULL PRIMARY KEY,
    owner_profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    personal_space_id   BLOB REFERENCES view_personal_spaces(id) ON DELETE CASCADE,
    name                TEXT NOT NULL,
    enabled             INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    match_mode          TEXT NOT NULL DEFAULT 'all' CHECK (match_mode IN ('all', 'any')),
    sort_order          INTEGER NOT NULL DEFAULT 0,
    files_automatically INTEGER NOT NULL DEFAULT 0 CHECK (files_automatically IN (0, 1)),
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL
);

CREATE TABLE doc_types (
    id                  BLOB NOT NULL PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE COLLATE NOCASE,
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL
);

CREATE TABLE editions (
    id           BLOB NOT NULL PRIMARY KEY,  -- UUID
    work_id      BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    format_label TEXT                        -- e.g. '4K Bluray', 'First Edition'
, wikidata_qid TEXT, placement_unmatched INTEGER NOT NULL DEFAULT 0 CHECK (placement_unmatched IN (0, 1)));

CREATE TABLE encode_jobs (
    id             BLOB NOT NULL PRIMARY KEY,
    asset_id       BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    owner_profile_id BLOB,
    owner_device_id  BLOB,
    profile_key    TEXT NOT NULL,
    source_hash    TEXT NOT NULL,
    status         TEXT NOT NULL,
    created_at     TEXT NOT NULL,
    scheduled_for  TEXT,
    started_at     TEXT,
    completed_at   TEXT,
    progress_pct   REAL NOT NULL DEFAULT 0,
    output_path    TEXT,
    output_bytes   INTEGER,
    last_error     TEXT,
    retry_count    INTEGER NOT NULL DEFAULT 0
, lease_owner TEXT NULL, lease_expires_at TEXT NULL);

CREATE TABLE enrichment_refresh_schedule (
  entity_type       TEXT NOT NULL,
  entity_id         BLOB NOT NULL,
  stage             TEXT NOT NULL,
  provider_id       TEXT NOT NULL,
  policy_key        TEXT NOT NULL,
  interval_days     INTEGER NOT NULL CHECK (interval_days > 0),
  last_success_at   TEXT,
  last_attempt_at   TEXT,
  next_due_at       TEXT NOT NULL,
  status            TEXT NOT NULL DEFAULT 'Scheduled',
  failure_count     INTEGER NOT NULL DEFAULT 0,
  retry_after       TEXT,
  operation_id      BLOB,
  reason            TEXT,
  updated_at        TEXT NOT NULL,
  PRIMARY KEY (entity_type, entity_id, stage, provider_id)
);

CREATE TABLE entity_artwork_links (
    id                  BLOB NOT NULL PRIMARY KEY,
    entity_id           BLOB NOT NULL,
    entity_type         TEXT NOT NULL,
    artwork_asset_id    BLOB NOT NULL REFERENCES artwork_assets(id) ON DELETE RESTRICT,
    role                TEXT NOT NULL CHECK(role IN ('Primary','Background','Portrait','Logo')),
    context             TEXT,
    source_asset_type   TEXT,
    is_preferred        INTEGER NOT NULL DEFAULT 0,
    is_user_override    INTEGER NOT NULL DEFAULT 0,
    sort_order          INTEGER NOT NULL DEFAULT 0,
    created_at          TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_at          TEXT,
    UNIQUE(entity_id, entity_type, artwork_asset_id, role, context)
);

CREATE TABLE entity_assets (
    id               BLOB PRIMARY KEY,
    entity_id        BLOB NOT NULL,
    entity_type      TEXT NOT NULL CHECK(entity_type IN ('Work','Edition','Person','Universe','FictionalEntity')),
    asset_type       TEXT NOT NULL CHECK(asset_type IN ('CoverArt','Headshot','Banner','Logo','NetworkLogo','StudioLogo','Background','SeasonPoster','SeasonThumb','EpisodeStill','CharacterPortrait')),
    image_url        TEXT,
    local_image_path TEXT,
    local_image_path_s TEXT,
    local_image_path_m TEXT,
    local_image_path_l TEXT,
    source_provider  TEXT,
    width_px         INTEGER,
    height_px        INTEGER,
    aspect_class     TEXT NOT NULL DEFAULT 'UnsupportedRect',
    primary_hex      TEXT,
    secondary_hex    TEXT,
    accent_hex       TEXT,
    asset_class      TEXT NOT NULL DEFAULT 'Artwork',
    storage_location TEXT NOT NULL DEFAULT 'Central',
    owner_scope      TEXT NOT NULL DEFAULT 'Unknown',
    is_preferred     INTEGER NOT NULL DEFAULT 0,
    is_user_override INTEGER NOT NULL DEFAULT 0,
    is_locally_exported   INTEGER NOT NULL DEFAULT 0,
    is_preferred_exported INTEGER NOT NULL DEFAULT 0,
    created_at       TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at       TEXT
, local_image_path_t TEXT);

CREATE TABLE entity_capability_states (
  id                  BLOB PRIMARY KEY,
  entity_id           BLOB NOT NULL,
  entity_kind         TEXT NOT NULL,
  media_type          TEXT,
  capability_id       TEXT NOT NULL,
  capability_kind     TEXT NOT NULL,
  capability_version  TEXT,
  sub_key             TEXT,
  status              TEXT NOT NULL,
  requiredness        TEXT NOT NULL DEFAULT 'optional',
  source              TEXT,
  confidence          REAL,
  artifact_count      INTEGER NOT NULL DEFAULT 0,
  artifact_summary    TEXT,
  result_summary      TEXT,
  last_operation_id   BLOB,
  first_attempted_at  TEXT,
  last_attempted_at   TEXT,
  succeeded_at        TEXT,
  next_retry_at       TEXT,
  stale               INTEGER NOT NULL DEFAULT 0,
  needs_rerun         INTEGER NOT NULL DEFAULT 0,
  missing_reason      TEXT,
  last_error          TEXT,
  last_outcome_category TEXT,
  created_at          TEXT NOT NULL,
  updated_at          TEXT NOT NULL
);

CREATE TABLE entity_events (
    id                BLOB NOT NULL PRIMARY KEY,
    entity_id         BLOB NOT NULL,
    entity_type       TEXT NOT NULL,
    event_type        TEXT NOT NULL,
    stage             INTEGER,
    trigger           TEXT NOT NULL,
    provider_id       TEXT,
    provider_name     TEXT,
    bridge_id_type    TEXT,
    bridge_id_value   TEXT,
    resolved_qid      TEXT,
    confidence        REAL,
    score_title       REAL,
    score_author      REAL,
    score_year        REAL,
    score_format      REAL,
    score_cross_field REAL,
    score_cover_art   REAL,
    score_composite   REAL,
    occurred_at       TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    detail            TEXT
);

CREATE TABLE entity_field_changes (
    id              BLOB NOT NULL PRIMARY KEY,
    event_id        BLOB NOT NULL REFERENCES entity_events(id) ON DELETE CASCADE,
    entity_id       BLOB NOT NULL,
    field           TEXT NOT NULL,
    old_value       TEXT,
    new_value       TEXT,
    old_provider_id TEXT,
    new_provider_id TEXT,
    confidence      REAL,
    is_file_original INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE entity_relationship_qualifiers (
    id                      BLOB NOT NULL PRIMARY KEY,
    relationship_id         BLOB NOT NULL REFERENCES entity_relationships(id) ON DELETE CASCADE,
    qualifier_type          TEXT NOT NULL,
    value                   TEXT NOT NULL,
    value_kind              TEXT NOT NULL DEFAULT 'Text',
    source_provider         TEXT,
    provenance              TEXT NOT NULL DEFAULT 'Wikidata',
    is_supplemental         INTEGER NOT NULL DEFAULT 0 CHECK (is_supplemental IN (0, 1)),
    confidence              REAL
);

CREATE TABLE entity_relationships (
    id                      BLOB NOT NULL PRIMARY KEY,
    statement_key           TEXT NOT NULL UNIQUE,
    subject_qid             TEXT NOT NULL,
    relationship_type       TEXT NOT NULL,
    object_qid              TEXT NOT NULL,
    confidence              REAL NOT NULL DEFAULT 0.9,
    context_work_qid        TEXT,
    source_provider         TEXT,
    provenance              TEXT NOT NULL DEFAULT 'Wikidata',
    is_supplemental         INTEGER NOT NULL DEFAULT 0 CHECK (is_supplemental IN (0, 1)),
    discovered_at           TEXT NOT NULL,
    start_time              TEXT,
    end_time                TEXT
);

CREATE TABLE "excluded_source_files" (
    id                     BLOB NOT NULL PRIMARY KEY,
    library_id             TEXT NOT NULL,
    source_id              TEXT NOT NULL,
    relative_path          TEXT NOT NULL,
    content_hash           TEXT,
    file_size              INTEGER,
    last_write_utc         TEXT,
    title                  TEXT,
    excluded_at            TEXT NOT NULL,
    excluded_by_account_id BLOB,
    excluded_by_name       TEXT,
    reason                 TEXT CHECK (reason IS NULL OR reason IN ('as_is', 'protected', 'delete_failed', 'ignored_by_you')),
    UNIQUE (source_id, relative_path)
);

CREATE TABLE "fictional_entities" (
    id                       BLOB NOT NULL PRIMARY KEY,
    wikidata_qid             TEXT NOT NULL UNIQUE,
    label                    TEXT NOT NULL,
    description              TEXT,
    entity_sub_type          TEXT NOT NULL
                                 CHECK (entity_sub_type IN ('Character', 'Location', 'Organization', 'Event', 'Object', 'Species', 'Concept')),
    fictional_universe_qid   TEXT,
    fictional_universe_label TEXT,
    image_url                TEXT,
    local_image_path         TEXT,
    created_at               TEXT NOT NULL,
    enriched_at              TEXT,
    wikidata_revision_id     INTEGER,
    added_by_user            INTEGER NOT NULL DEFAULT 0 CHECK (added_by_user IN (0, 1))
);

CREATE TABLE "fictional_entity_user_overrides" (
    entity_id      BLOB NOT NULL PRIMARY KEY REFERENCES fictional_entities(id) ON DELETE CASCADE,
    label          TEXT,
    description    TEXT,
    updated_at     TEXT NOT NULL DEFAULT (datetime('now'))
, aliases_json TEXT, belongs_to_entity_id BLOB REFERENCES fictional_entities(id) ON DELETE SET NULL, is_hidden INTEGER NOT NULL DEFAULT 0 CHECK (is_hidden IN (0, 1)), hide_provider_artwork INTEGER NOT NULL DEFAULT 0 CHECK (hide_provider_artwork IN (0, 1)));

CREATE TABLE fictional_entity_work_links (
    id                   BLOB NOT NULL PRIMARY KEY,
    appearance_key       TEXT NOT NULL UNIQUE,
    entity_id            BLOB NOT NULL REFERENCES fictional_entities(id) ON DELETE CASCADE,
    work_qid             TEXT NOT NULL,
    work_label           TEXT,
    link_type            TEXT NOT NULL DEFAULT 'appears_in',
    appearance_role      TEXT,
    work_context         TEXT,
    anchor_kind          TEXT,
    anchor_value         TEXT,
    narrative_time_index TEXT,
    start_time           TEXT,
    end_time             TEXT,
    spoiler_for_work_qid TEXT,
    source_provider      TEXT,
    provenance           TEXT NOT NULL DEFAULT 'Wikidata',
    is_supplemental      INTEGER NOT NULL DEFAULT 0 CHECK (is_supplemental IN (0, 1)),
    confidence           REAL
);

CREATE TABLE file_hash_cache (
    absolute_path TEXT COLLATE NOCASE NOT NULL PRIMARY KEY,
    size_bytes    INTEGER NOT NULL,
    mtime_utc     TEXT    NOT NULL,
    sha256        TEXT    NOT NULL,
    cached_at     TEXT    NOT NULL
);

CREATE TABLE file_write_runs (
    id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
    anchor_at TEXT NOT NULL,
    last_run_started_at TEXT,
    last_run_finished_at TEXT,
    last_run_written INTEGER,
    last_run_failed INTEGER,
    last_run_kept INTEGER
, last_run_filed INTEGER);

CREATE TABLE folder_first_check_files (
    seq         INTEGER PRIMARY KEY AUTOINCREMENT,
    source_id   TEXT NOT NULL REFERENCES folder_first_checks(source_id) ON DELETE CASCADE,
    asset_id    BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    outcome     TEXT NOT NULL CHECK (outcome IN ('matched', 'unmatched', 'needs_review')),
    recorded_at TEXT NOT NULL,
    UNIQUE (source_id, asset_id)
);

CREATE TABLE folder_first_checks (
    source_id            TEXT NOT NULL PRIMARY KEY,
    library_id           TEXT NOT NULL,
    path                 TEXT NOT NULL,
    path_prefix          TEXT NOT NULL CHECK (length(path_prefix) >= 1),
    path_prefix_folded   TEXT NOT NULL,
    path_range_end_folded TEXT NOT NULL,
    state                TEXT NOT NULL CHECK (state IN ('checking', 'passed', 'paused', 'kept_going')),
    tried                INTEGER NOT NULL DEFAULT 0 CHECK (tried >= 0),
    unmatched            INTEGER NOT NULL DEFAULT 0 CHECK (unmatched >= 0),
    started_at           TEXT NOT NULL,
    ended_at             TEXT
);

CREATE TABLE folder_kind_changes (
    operation_id      BLOB NOT NULL PRIMARY KEY,
    source_id         BLOB NOT NULL,
    from_library_id   TEXT NOT NULL,
    to_library_id     TEXT NOT NULL,
    from_kind_key     TEXT NOT NULL,
    to_kind_key       TEXT NOT NULL,
    target_media_type TEXT NOT NULL,
    target_is_plain   INTEGER NOT NULL CHECK (target_is_plain IN (0, 1)),
    starts_first_check INTEGER NOT NULL CHECK (starts_first_check IN (0, 1)),
    started_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL, -- the administrator's profile that started the change (nullable); the activity entry names them
    repairs_operation_id BLOB,                 -- the earlier change of this folder whose failed files this one retries (nullable)
    created_at        TEXT NOT NULL,           -- ISO 8601 UTC
    config_applied_at TEXT                     -- ISO 8601 UTC; null until the folder has moved to the new library
);

CREATE TABLE folder_organise_log (
  operation_id BLOB NOT NULL,
  source_id    BLOB NOT NULL,
  old_path     TEXT NOT NULL,
  new_path     TEXT NOT NULL,
  outcome      TEXT NOT NULL,
  at           TEXT NOT NULL,
  detail       TEXT,
  PRIMARY KEY (operation_id, old_path)
);

CREATE TABLE household_library_hidden (
    household_id          BLOB NOT NULL REFERENCES households(id) ON DELETE CASCADE,
    library_id            BLOB NOT NULL,
    created_at            TEXT NOT NULL,
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    PRIMARY KEY (household_id, library_id)
);

CREATE TABLE household_message_dismissals (
    message_id    BLOB NOT NULL REFERENCES household_messages(id) ON DELETE CASCADE,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    dismissed_at  TEXT NOT NULL,
    PRIMARY KEY (message_id, profile_id)
);

CREATE TABLE household_message_recipients (
    message_id  BLOB NOT NULL REFERENCES household_messages(id) ON DELETE CASCADE,
    profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    PRIMARY KEY (message_id, profile_id)
);

CREATE TABLE household_messages (
    id                  BLOB NOT NULL PRIMARY KEY,
    body                TEXT NOT NULL,
    audience            TEXT NOT NULL CHECK (audience IN ('everyone', 'chosen')),
    sent_by_profile_id  BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL,       -- ISO 8601 UTC
    expires_at          TEXT NOT NULL        -- ISO 8601 UTC
);

CREATE TABLE household_worlds (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_hash TEXT NOT NULL,
    revision TEXT NOT NULL,
    facts TEXT NOT NULL,
    PRIMARY KEY(profile_id, asset_id)
);

CREATE TABLE households (
    id         BLOB NOT NULL PRIMARY KEY,
    name       TEXT NOT NULL,
    created_at TEXT NOT NULL,
    is_default INTEGER NOT NULL DEFAULT 0 CHECK (is_default IN (0, 1)), kid_watch_level TEXT NOT NULL DEFAULT 'PG' CHECK (kid_watch_level IN ('G', 'PG', 'PG-13', 'R')), kid_read_level TEXT NOT NULL DEFAULT 'PG' CHECK (kid_read_level IN ('G', 'PG', 'PG-13', 'R')), kid_listen_level TEXT NOT NULL DEFAULT 'PG' CHECK (kid_listen_level IN ('G', 'PG', 'PG-13', 'R')), kid_show_unrated INTEGER NOT NULL DEFAULT 1 CHECK (kid_show_unrated IN (0, 1)));

CREATE TABLE identity_audit_events (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id  BLOB REFERENCES accounts(id) ON DELETE SET NULL,
    profile_id  BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    session_id  BLOB,
    event_type  TEXT NOT NULL,
    succeeded   INTEGER NOT NULL CHECK (succeeded IN (0, 1)),
    detail      TEXT,
    occurred_at TEXT NOT NULL
);

CREATE TABLE identity_jobs (
    id                     BLOB PRIMARY KEY,
    entity_id              BLOB NOT NULL,
    entity_type            TEXT NOT NULL,
    media_type             TEXT NOT NULL,
    state                  TEXT NOT NULL DEFAULT 'Queued',
    pass                   TEXT NOT NULL DEFAULT 'Quick',
    attempt_count          INTEGER NOT NULL DEFAULT 0,
    poison_attempt_count   INTEGER NOT NULL DEFAULT 0,
    last_outcome_category  TEXT,
    lease_owner            TEXT,
    lease_expires_at       TEXT,
    selected_candidate_id  BLOB,
    resolved_qid          TEXT,
    last_error             TEXT,
    next_retry_at          TEXT,
    created_at             TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at             TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE image_cache (
    content_hash  TEXT NOT NULL PRIMARY KEY,
    file_path     TEXT NOT NULL,
    source_url    TEXT,
    downloaded_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
, is_user_override INTEGER NOT NULL DEFAULT 0, phash INTEGER);

CREATE TABLE image_cache_sources (
    source_url    TEXT NOT NULL PRIMARY KEY,
    content_hash  TEXT NOT NULL,
    first_seen_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    FOREIGN KEY(content_hash) REFERENCES image_cache(content_hash) ON DELETE CASCADE
);

CREATE TABLE import_upload_pieces (
    upload_id   BLOB NOT NULL REFERENCES import_uploads(id) ON DELETE CASCADE,
    piece_index INTEGER NOT NULL CHECK (piece_index >= 0),
    received_at TEXT NOT NULL,               -- ISO 8601 UTC
    PRIMARY KEY (upload_id, piece_index)
) WITHOUT ROWID;

CREATE TABLE import_uploads (
    id                 BLOB NOT NULL PRIMARY KEY,
    created_by         BLOB NOT NULL,        -- the administrator's profile id
    kind_key           TEXT NOT NULL,        -- the library kind the file was dropped on (movies, music, ...)
    library_id         TEXT,                 -- the library named for a kind that has several; null means the kind's own
    type_label         TEXT NOT NULL,        -- the Import folder type the kind maps to (Movies, TV, Music, ...)
    file_name          TEXT NOT NULL,        -- the cleaned name asked for; the saved name is chosen when the upload completes
    total_bytes        INTEGER NOT NULL CHECK (total_bytes > 0),
    piece_bytes        INTEGER NOT NULL CHECK (piece_bytes > 0),
    piece_count        INTEGER NOT NULL CHECK (piece_count > 0),
    working_path       TEXT NOT NULL,        -- the hidden working file, inside <Import folder>/.data/uploads
    destination_folder TEXT NOT NULL,        -- the Import folder's sub-folder for the kind
    state              TEXT NOT NULL DEFAULT 'open' CHECK (state IN ('open', 'completed', 'cancelled')),
    final_path         TEXT,                 -- set when the upload completes
    created_at         TEXT NOT NULL,        -- ISO 8601 UTC
    last_piece_at      TEXT NOT NULL,        -- ISO 8601 UTC; starts as created_at, moves with every new piece
    closed_at          TEXT                  -- ISO 8601 UTC; set when the upload completes or is cancelled
);

CREATE TABLE ingestion_log (
    id                BLOB NOT NULL PRIMARY KEY,
    file_path         TEXT NOT NULL,
    media_asset_id    BLOB,
    content_hash      TEXT,
    status            TEXT NOT NULL DEFAULT 'detected',
    media_type        TEXT,
    confidence_score  REAL,
    detected_title    TEXT,
    normalized_title  TEXT,
    wikidata_qid      TEXT,
    error_detail      TEXT,
    created_at        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_at        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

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

CREATE TABLE internet_radio_settings (
    id          INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
    enabled     INTEGER NOT NULL DEFAULT 0 CHECK (enabled IN (0, 1)),
    updated_at  TEXT    NOT NULL                -- ISO 8601 UTC
);

CREATE TABLE item_extra_groups (
    id          BLOB NOT NULL PRIMARY KEY,
    item_folder TEXT NOT NULL COLLATE NOCASE,
    name        TEXT NOT NULL COLLATE NOCASE,
    sort_order  INTEGER NOT NULL DEFAULT 0,
    source      TEXT NOT NULL DEFAULT 'you' CHECK (source IN ('folder', 'you')),
    created_at  TEXT NOT NULL,
    UNIQUE (item_folder, name)
);

CREATE TABLE item_extra_tag_links (
    extra_id BLOB NOT NULL REFERENCES item_extras(id) ON DELETE CASCADE,
    tag_id   BLOB NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
    added_at TEXT NOT NULL,
    PRIMARY KEY (extra_id, tag_id)
);

CREATE TABLE item_extras (
    id               BLOB NOT NULL PRIMARY KEY,
    library_id       TEXT NOT NULL,
    item_folder      TEXT NOT NULL COLLATE NOCASE,
    file_path        TEXT NOT NULL COLLATE NOCASE UNIQUE,
    kind             TEXT NOT NULL CHECK (kind IN ('document', 'picture', 'clip')),
    origin           TEXT NOT NULL DEFAULT 'rule' CHECK (origin IN ('rule', 'user_extra', 'user_episode')),
    title            TEXT NOT NULL,
    group_key        TEXT,
    sort_order       INTEGER NOT NULL DEFAULT 0,
    size_bytes       INTEGER NOT NULL DEFAULT 0,
    duration_seconds REAL,
    page_count       INTEGER,
    target_season    INTEGER,
    target_episode   INTEGER,
    found_at         TEXT NOT NULL
, extra_kind TEXT
    CHECK (extra_kind IS NULL OR extra_kind IN ('trailer', 'featurette', 'behind_the_scenes', 'deleted_scene', 'interview', 'document', 'pictures', 'other_clip')), place_season INTEGER, place_episode INTEGER, place_track INTEGER, own_title TEXT, own_description TEXT, role TEXT, inferred_role TEXT, group_id BLOB REFERENCES item_extra_groups(id) ON DELETE SET NULL, group_source TEXT
    CHECK (group_source IS NULL OR group_source IN ('folder', 'you')), inferred_group TEXT, scope TEXT, inferred_scope TEXT NOT NULL DEFAULT 'root', alongside TEXT, inferred_alongside TEXT, missing_since TEXT);

CREATE TABLE "kept_fixes" (
    fingerprint   TEXT NOT NULL CHECK (length(fingerprint) = 64),
    kind          TEXT NOT NULL CHECK (kind IN ('match', 'series_placement', 'episode_coverage', 'edition_move', 'parent_match')),
    fix_json      TEXT NOT NULL,
    kept_at       TEXT NOT NULL,   -- ISO 8601 UTC, when the fix was brought in
    deferred_at   TEXT,
    settled_tries INTEGER NOT NULL DEFAULT 0,
    last_tried_at TEXT,
    PRIMARY KEY (fingerprint, kind)
) WITHOUT ROWID;

CREATE TABLE lens_marks (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_hash TEXT NOT NULL,
    sender BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    source_id BLOB NOT NULL,
    category TEXT NOT NULL CHECK(category IN ('Shared','World')),
    label TEXT NOT NULL,
    kind TEXT NOT NULL,
    seconds REAL NOT NULL,
    locator TEXT,
    PRIMARY KEY(profile_id, asset_id, sender, source_id, category)
);

CREATE TABLE library_health_changes (
    claim_id BLOB PRIMARY KEY NOT NULL REFERENCES metadata_claims(id) ON DELETE CASCADE,
    repair_id BLOB NOT NULL,
    before_json TEXT,
    applied_revision TEXT NOT NULL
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

CREATE TABLE live_tv_recording_permissions (
    profile_id BLOB PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    allowed    INTEGER NOT NULL CHECK (allowed IN (0, 1)),
    updated_at TEXT NOT NULL
);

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

CREATE TABLE live_tv_recording_settings (
    id                     INTEGER PRIMARY KEY CHECK (id = 1),
    recordings_folder      TEXT NULL,
    destination_library_id TEXT NULL,
    destination_source_id  TEXT NULL,
    updated_at             TEXT NOT NULL
);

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

CREATE TABLE live_tv_source_groups (
    source_id     BLOB NOT NULL REFERENCES live_tv_sources(id) ON DELETE CASCADE,
    name          TEXT NOT NULL,
    channel_count INTEGER NOT NULL DEFAULT 0,
    is_enabled    INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (source_id, name)
);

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

CREATE TABLE local_file_sources (
    id                  BLOB NOT NULL PRIMARY KEY,
    file_id             BLOB NOT NULL REFERENCES local_files(id) ON DELETE CASCADE,
    library_id          BLOB NOT NULL,
    source_id           BLOB REFERENCES view_sources(id) ON DELETE SET NULL,
    device_id           BLOB REFERENCES view_devices(id) ON DELETE SET NULL,
    file_path           TEXT NOT NULL,
    modified_at         TEXT NOT NULL,
    indexed_at          TEXT NOT NULL, missing_since TEXT,
    UNIQUE (library_id, file_path COLLATE NOCASE)
);

CREATE TABLE local_files (
    id                  BLOB NOT NULL PRIMARY KEY,
    content_hash        TEXT NOT NULL UNIQUE COLLATE NOCASE,
    byte_size           INTEGER NOT NULL CHECK (byte_size >= 0),
    mime_type           TEXT NOT NULL,
    extension           TEXT,
    created_at          TEXT NOT NULL
);

CREATE TABLE local_item_annotations (
    id                  BLOB NOT NULL PRIMARY KEY,
    item_id             BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    annotation_kind     TEXT NOT NULL,
    annotation_value    TEXT NOT NULL,
    confidence          REAL CHECK (confidence IS NULL OR (confidence >= 0 AND confidence <= 1)),
    source              TEXT NOT NULL,
    model_name          TEXT,
    model_version       TEXT,
    provenance_json     TEXT,
    created_at          TEXT NOT NULL,
    reviewed_at         TEXT
);

CREATE TABLE local_item_files (
    item_id             BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    file_id             BLOB NOT NULL REFERENCES local_files(id) ON DELETE RESTRICT,
    role                TEXT NOT NULL
                            CHECK (role IN ('primary', 'original', 'live_photo_video', 'raw',
                                            'jpeg', 'sidecar', 'audio_companion', 'derivative')),
    derivative_kind     TEXT,
    position            INTEGER NOT NULL DEFAULT 0,
    added_at            TEXT NOT NULL,
    PRIMARY KEY (item_id, file_id, role)
);

CREATE TABLE local_item_metadata (
    item_id             BLOB NOT NULL PRIMARY KEY REFERENCES local_items(id) ON DELETE CASCADE,
    width               INTEGER CHECK (width IS NULL OR width >= 0),
    height              INTEGER CHECK (height IS NULL OR height >= 0),
    duration_seconds    REAL CHECK (duration_seconds IS NULL OR duration_seconds >= 0),
    page_count          INTEGER CHECK (page_count IS NULL OR page_count >= 0),
    device_make         TEXT,
    device_model        TEXT,
    latitude            REAL CHECK (latitude IS NULL OR (latitude >= -90 AND latitude <= 90)),
    longitude           REAL CHECK (longitude IS NULL OR (longitude >= -180 AND longitude <= 180)),
    location_name       TEXT,
    location_city       TEXT,
    location_region     TEXT,
    location_country    TEXT,
    location_country_code TEXT,
    location_source     TEXT,
    location_user_override INTEGER NOT NULL DEFAULT 0 CHECK (location_user_override IN (0, 1)),
    embedded_latitude   REAL CHECK (embedded_latitude IS NULL OR (embedded_latitude >= -90 AND embedded_latitude <= 90)),
    embedded_longitude  REAL CHECK (embedded_longitude IS NULL OR (embedded_longitude >= -180 AND embedded_longitude <= 180)),
    description         TEXT,
    lens_model          TEXT,
    exposure_time       TEXT,
    aperture            REAL,
    iso                 INTEGER,
    focal_length_mm     REAL,
    video_codec         TEXT,
    frame_rate          REAL,
    document_text       TEXT,
    text_source         TEXT CHECK (text_source IS NULL OR text_source IN ('embedded', 'ocr', 'mixed', 'none')),
    metadata_json       TEXT,
    updated_at          TEXT NOT NULL
, dynamic_range TEXT CHECK (dynamic_range IN ('hdr', 'sdr')), range_encoding TEXT, gain_map_type TEXT, range_version INTEGER, scan_version INTEGER, scan_created_at TEXT);

CREATE TABLE local_item_search_keys (
    rowid               INTEGER PRIMARY KEY AUTOINCREMENT,
    item_id             BLOB NOT NULL UNIQUE REFERENCES local_items(id) ON DELETE CASCADE
);

CREATE TABLE local_item_tag_links (
    item_id             BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    tag_id              BLOB NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
    added_at            TEXT NOT NULL,
    PRIMARY KEY (item_id, tag_id)
);

CREATE TABLE local_items (
    id                  BLOB NOT NULL PRIMARY KEY,
    scope_kind          TEXT NOT NULL CHECK (scope_kind IN ('personal','shared')),
    personal_space_id   BLOB REFERENCES view_personal_spaces(id) ON DELETE CASCADE,
    owner_profile_id    BLOB REFERENCES profiles(id) ON DELETE CASCADE,
    library_id          BLOB NOT NULL,
    media_kind          TEXT NOT NULL
                            CHECK (media_kind IN ('image', 'video', 'document', 'audio', 'other')),
    title               TEXT,
    primary_file_name   TEXT NOT NULL,
    primary_mime_type   TEXT NOT NULL,
    captured_at         TEXT,
    embedded_captured_at TEXT,
    captured_at_user_override INTEGER NOT NULL DEFAULT 0 CHECK (captured_at_user_override IN (0, 1)),
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL,
    favorite            INTEGER NOT NULL DEFAULT 0 CHECK (favorite IN (0, 1)),
    hidden              INTEGER NOT NULL DEFAULT 0 CHECK (hidden IN (0, 1)),
    archived_at         TEXT,
    trashed_at          TEXT, content_kind TEXT
    CHECK (content_kind IS NULL OR content_kind IN ('photos', 'personal_videos', 'documents')), added_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL, missing_since TEXT, part_missing INTEGER NOT NULL DEFAULT 0 CHECK (part_missing IN (0, 1)), rating INTEGER NOT NULL DEFAULT 0 CHECK (rating BETWEEN 0 AND 5), photo_stack_id BLOB, photo_stack_order INTEGER, photo_keep_with BLOB REFERENCES local_items(id) ON DELETE SET NULL,
    CHECK ((scope_kind = 'personal' AND personal_space_id IS NOT NULL AND owner_profile_id IS NOT NULL)
        OR (scope_kind = 'shared' AND personal_space_id IS NULL AND owner_profile_id IS NULL)),
    UNIQUE (personal_space_id, id)
);

CREATE TABLE manual_activity_days (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    finished INTEGER NOT NULL CHECK(finished IN (0,1)),
    PRIMARY KEY(profile_id,work_id,day)
);

CREATE TABLE manual_copy_progress (
    id BLOB PRIMARY KEY,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    label TEXT NOT NULL,
    unit TEXT NOT NULL CHECK(unit IN ('Page','Chapter','Episode','Track','Minutes','Percent')),
    position INTEGER NOT NULL CHECK(position>=0),
    total INTEGER CHECK(total>0 AND total>=position),
    finished INTEGER NOT NULL CHECK(finished IN (0,1)),
    revision INTEGER NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE(profile_id,work_id,label)
);

CREATE TABLE media_artwork_writeback (
    media_asset_id BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE,
    desired_artwork_asset_id BLOB NOT NULL,
    desired_version TEXT,
    embedded_artwork_asset_id BLOB,
    status TEXT NOT NULL CHECK(status IN ('pending','writing','embedded','failed')),
    attempts INTEGER NOT NULL DEFAULT 0,
    last_error TEXT,
    file_modified_utc TEXT,
    file_size_bytes INTEGER,
    updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE media_asset_chapters (
    asset_id       BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    chapter_index  INTEGER NOT NULL CHECK (chapter_index >= 0),
    start_ms       INTEGER NOT NULL CHECK (start_ms >= 0),
    end_ms         INTEGER CHECK (end_ms IS NULL OR end_ms >= start_ms),
    title          TEXT,
    PRIMARY KEY (asset_id, chapter_index)
);

CREATE TABLE media_asset_coverage (
    asset_id      BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    work_id       BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    position      INTEGER NOT NULL CHECK (position >= 1),
    start_seconds REAL,
    end_seconds   REAL,
    source        TEXT NOT NULL
                      CHECK (source IN ('filename', 'chapters', 'manual', 'provider_runtime')),
    PRIMARY KEY (asset_id, work_id),
    UNIQUE (asset_id, position),
    CHECK (start_seconds IS NULL OR start_seconds >= 0),
    CHECK (end_seconds IS NULL OR start_seconds IS NULL OR end_seconds >= start_seconds)
);

CREATE TABLE media_assets (
    id             BLOB NOT NULL PRIMARY KEY,  -- UUID
    edition_id     BLOB NOT NULL REFERENCES editions(id) ON DELETE CASCADE,
    content_hash   TEXT NOT NULL UNIQUE,       -- reconciliation key; SHA-256 hex, lowercase
    file_path_root TEXT NOT NULL,              -- FS path, no BLOBs
    presented_at   TEXT,                       -- first time the asset became visible in browse
    status         TEXT NOT NULL DEFAULT 'Normal'
                       CHECK (status IN ('Normal', 'Conflicted', 'Orphaned')),

    -- ── Auto re-tag sweep state (M-084) ──────────────────────────────
    -- writeback_fields_hash: applied SHA-256 only for verified writes;
    -- unverified:/unsupported: prefixes record a bounded attempt for one
    -- config/adapter hash. NULL means no sweep attempt.
    writeback_fields_hash    TEXT,
    -- writeback_status: 'ok' | 'pending' | 'retry' | 'failed' |
    -- 'unverified' | 'unsupported'. NULL until
    -- the sweep first touches the asset.
    writeback_status         TEXT,
    writeback_last_error     TEXT,
    writeback_attempts       INTEGER NOT NULL DEFAULT 0,
    -- writeback_next_retry_at: unix epoch seconds — used by the sweep
    -- worker to skip rows whose retry window hasn't opened yet.
    writeback_next_retry_at  INTEGER
, library_id TEXT, is_orphaned INTEGER NOT NULL DEFAULT 0, orphaned_at TEXT,
    rendition_purpose TEXT NOT NULL DEFAULT 'Original'
        CHECK(rendition_purpose IN ('Original','Mobile','Offline','Compatibility','Other')),
    derived_from_asset_id BLOB REFERENCES media_assets(id) ON DELETE SET NULL,
    encoder_profile_version TEXT,
    rendition_width INTEGER,
    rendition_height INTEGER,
    rendition_bitrate_bps INTEGER,
    rendition_video_codec TEXT,
    rendition_audio_codec TEXT,
    rendition_dynamic_range TEXT,
    rendition_audio_layout TEXT,
    rendition_generated_at TEXT,
    rendition_source_fingerprint TEXT,
    CHECK(derived_from_asset_id IS NULL OR derived_from_asset_id != id));

CREATE TABLE media_editor_commit_artwork (
    operation_token TEXT NOT NULL PRIMARY KEY REFERENCES media_editor_commits(operation_token) ON DELETE CASCADE,
    owner_work_id BLOB NOT NULL,
    artwork_asset_id BLOB NOT NULL,
    expected_preference_revision TEXT NOT NULL,
    previous_preferred_ids_json TEXT NOT NULL,
    affected_asset_ids_json TEXT NOT NULL,
    committed_at TEXT NOT NULL
);

CREATE TABLE media_editor_commit_items (
    operation_token TEXT NOT NULL REFERENCES media_editor_commits(operation_token) ON DELETE CASCADE,
    asset_id BLOB NOT NULL,
    source_edition_id BLOB NOT NULL,
    source_work_id BLOB NOT NULL,
    target_work_id BLOB NOT NULL,
    source_season_work_id BLOB NOT NULL,
    target_season_work_id BLOB NOT NULL,
    PRIMARY KEY (operation_token, asset_id)
);

CREATE TABLE media_editor_commits (
    operation_token TEXT NOT NULL PRIMARY KEY,
    request_hash TEXT NOT NULL,
    asset_id BLOB NOT NULL,
    source_work_id BLOB NOT NULL,
    target_work_id BLOB NOT NULL,
    target_tvdb_episode_id TEXT NOT NULL,
    committed_at TEXT NOT NULL,
    sync_state TEXT NOT NULL DEFAULT 'pending'
);

CREATE TABLE media_editor_edition_artwork_commits (
    operation_token TEXT NOT NULL PRIMARY KEY,
    request_hash TEXT NOT NULL,
    edition_id BLOB NOT NULL,
    work_id BLOB NOT NULL,
    artwork_asset_id BLOB NOT NULL,
    expected_revision TEXT NOT NULL,
    previous_preferred_ids_json TEXT NOT NULL,
    affected_assets_json TEXT NOT NULL,
    committed_at TEXT NOT NULL
);

CREATE TABLE media_editor_music_pairing_commit_items (
    operation_token TEXT NOT NULL REFERENCES media_editor_music_pairing_commits(operation_token) ON DELETE CASCADE,
    asset_id BLOB NOT NULL,
    edition_id BLOB NOT NULL,
    work_id BLOB NOT NULL,
    release_id TEXT NOT NULL,
    release_track_id TEXT NOT NULL,
    PRIMARY KEY (operation_token, asset_id)
);

CREATE TABLE media_editor_music_pairing_commits (
    operation_token TEXT NOT NULL PRIMARY KEY,
    request_hash TEXT NOT NULL,
    committed_at TEXT NOT NULL
);

CREATE TABLE media_editor_preferred_artwork_commits (
    operation_token TEXT NOT NULL PRIMARY KEY,
    request_hash TEXT NOT NULL,
    owner_work_id BLOB NOT NULL,
    owner_scope TEXT NOT NULL,
    role TEXT NOT NULL,
    artwork_asset_id BLOB NOT NULL,
    expected_owner_revision TEXT NOT NULL,
    previous_preferred_ids_json TEXT NOT NULL,
    affected_assets_json TEXT NOT NULL,
    committed_at TEXT NOT NULL
);

CREATE TABLE "media_file_write_intents" (
    id BLOB NOT NULL PRIMARY KEY,
    target_kind TEXT NOT NULL CHECK (target_kind IN ('media_asset', 'view_item')),
    asset_id BLOB REFERENCES media_assets(id) ON DELETE CASCADE,
    local_item_id BLOB REFERENCES local_items(id) ON DELETE CASCADE,
    generation INTEGER NOT NULL DEFAULT 1,
    operation_token TEXT NOT NULL,
    trigger TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending'
        CHECK (status IN ('pending', 'writing', 'verified', 'blocked', 'unsupported', 'failed')),
    attempts INTEGER NOT NULL DEFAULT 0,
    lease_expires_at TEXT,
    last_error TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    completed_at TEXT,
    move_step TEXT CHECK (move_step IS NULL OR move_step IN ('waiting', 'held', 'requested', 'planned', 'moved', 'checked')),
    move_origin TEXT CHECK (move_origin IS NULL OR move_origin IN ('person', 'filing')),
    move_source_path TEXT,
    move_target_path TEXT,
    move_source_hash TEXT,
    move_generation INTEGER,
    next_attempt_at TEXT,
    recovery_attempts INTEGER NOT NULL DEFAULT 0,
    claimed_run_id TEXT,
    CHECK ((target_kind = 'media_asset' AND asset_id IS NOT NULL AND local_item_id IS NULL)
        OR (target_kind = 'view_item' AND local_item_id IS NOT NULL AND asset_id IS NULL)),
    CHECK ((move_step IS NULL) = (move_origin IS NULL)),
    CHECK (move_step IS NULL OR move_step IN ('requested', 'planned', 'moved', 'checked') OR move_origin = 'filing')
);

CREATE TABLE media_inspection_holds (
    asset_id BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE,
    tool_id  TEXT NOT NULL,   -- the tool that is missing, for example ffmpeg
    held_at  TEXT NOT NULL    -- ISO 8601 UTC
);

CREATE TABLE media_operation_events (
  id             BLOB PRIMARY KEY,
  operation_id   BLOB NOT NULL,
  entity_id      BLOB,
  event_type     TEXT NOT NULL,
  old_status     TEXT,
  new_status     TEXT,
  old_stage      TEXT,
  new_stage      TEXT,
  message        TEXT,
  detail_json    TEXT,
  occurred_at    TEXT NOT NULL
);

CREATE TABLE media_operations (
  id                  BLOB PRIMARY KEY,
  operation_type      TEXT NOT NULL,
  operation_kind      TEXT NOT NULL,
  entity_id           BLOB,
  entity_kind         TEXT,
  source_path         TEXT,
  content_hash        TEXT,
  capability_id       TEXT,
  capability_version  TEXT,
  sub_key             TEXT,
  plugin_id           TEXT,
  plugin_version      TEXT,
  provider_id         TEXT,
  model_id            TEXT,
  status              TEXT NOT NULL,
  stage               TEXT,
  priority            INTEGER NOT NULL DEFAULT 100,
  queue_name          TEXT NOT NULL DEFAULT 'default',
  position_key        INTEGER NOT NULL,
  attempt_count       INTEGER NOT NULL DEFAULT 0,
  poison_attempt_count INTEGER NOT NULL DEFAULT 0,
  lease_owner         TEXT,
  lease_expires_at    TEXT,
  heartbeat_at        TEXT,
  next_retry_at       TEXT,
  progress_percent    INTEGER NOT NULL DEFAULT 0,
  items_total         INTEGER NOT NULL DEFAULT 0,
  items_completed     INTEGER NOT NULL DEFAULT 0,
  items_failed        INTEGER NOT NULL DEFAULT 0,
  result_summary      TEXT,
  last_error          TEXT,
  last_outcome_category TEXT,
  missing_reason      TEXT,
  created_at          TEXT NOT NULL,
  started_at          TEXT,
  updated_at          TEXT NOT NULL,
  completed_at        TEXT,
  idempotency_key     TEXT NOT NULL
, requested_audience TEXT NULL);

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

CREATE TABLE metadata_claims (
    id          BLOB NOT NULL PRIMARY KEY,  -- UUID
    entity_id   BLOB NOT NULL,              -- FK → works.id | editions.id (polymorphic)
    provider_id BLOB NOT NULL REFERENCES metadata_providers(id),
    decision_source_provider_id BLOB REFERENCES metadata_providers(id),
    observation_set_id BLOB,
    claim_key   TEXT NOT NULL,
    claim_value TEXT NOT NULL,
    confidence  REAL NOT NULL DEFAULT 1.0,
    -- Timestamp used by the scoring engine for stale-claim time-decay.
    -- Spec: Phase 6 – Stale Claim Handling.
    claimed_at     TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    -- When 1, the scoring engine treats this claim as unconditional winner
    -- (confidence 1.0); no automated provider may set this to 1.
    -- Spec: Phase 8 – Field-Level Arbitration § User-Locked Claims.
    is_user_locked INTEGER NOT NULL DEFAULT 0
                       CHECK (is_user_locked IN (0, 1)),
    is_current     INTEGER NOT NULL DEFAULT 1
                       CHECK (is_current IN (0, 1)),
    superseded_at  TEXT
);

CREATE TABLE metadata_providers (
    id         BLOB    NOT NULL PRIMARY KEY,  -- UUID
    name       TEXT    NOT NULL UNIQUE,
    version    TEXT    NOT NULL,
    is_enabled INTEGER NOT NULL DEFAULT 1     -- BOOLEAN: 1=true, 0=false
);

CREATE TABLE music_copy_reviews (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    first_asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    second_asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    recording_key TEXT NOT NULL,
    decision TEXT NOT NULL CHECK (decision IN ('keep', 'alternate', 'ignore')),
    CHECK (first_asset_id <> second_asset_id),
    PRIMARY KEY (profile_id, first_asset_id, second_asset_id)
);

CREATE TABLE music_play_active_segments (
    profile_id             BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    work_id                BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id               BLOB REFERENCES media_assets(id) ON DELETE SET NULL,
    queue_item_id          BLOB,
    started_at             TEXT NOT NULL,
    last_position_seconds  REAL NOT NULL DEFAULT 0.0,
    listened_seconds       REAL NOT NULL DEFAULT 0.0,
    duration_seconds       REAL,
    qualified              INTEGER NOT NULL DEFAULT 0 CHECK (qualified IN (0, 1)),
    last_heartbeat_at      TEXT NOT NULL
);

CREATE TABLE music_play_stats (
    profile_id             BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id                BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    play_count             INTEGER NOT NULL DEFAULT 0,
    last_played_at         TEXT NOT NULL,
    PRIMARY KEY (profile_id, work_id)
);

CREATE TABLE narration_evidence (
    asset_id BLOB PRIMARY KEY NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    content_hash TEXT NOT NULL,
    work_qid TEXT NOT NULL,
    universe_qid TEXT NOT NULL,
    samples INTEGER NOT NULL,
    hits TEXT NOT NULL,
    retry_after INTEGER NOT NULL
);

CREATE TABLE narrative_root_user_overrides (
    qid            TEXT NOT NULL PRIMARY KEY REFERENCES narrative_roots(qid) ON DELETE CASCADE,
    label          TEXT NOT NULL,
    description    TEXT,
    updated_at     TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE narrative_roots (
    qid         TEXT NOT NULL PRIMARY KEY,
    label       TEXT NOT NULL,
    level       TEXT NOT NULL
                    CHECK (level IN ('Universe', 'Franchise', 'Series', 'Standalone')),
    parent_qid  TEXT,
    created_at  TEXT NOT NULL
);

CREATE TABLE notebook_annotations (
    id BLOB NOT NULL PRIMARY KEY,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    original_hash TEXT NOT NULL,
    source_json TEXT NOT NULL,
    notebook TEXT,
    import_key TEXT,
    created_at TEXT NOT NULL,
    UNIQUE(profile_id,asset_id,import_key)
);

CREATE TABLE notification_channel_state (
    channel_id            TEXT    NOT NULL PRIMARY KEY,   -- dashboard, email or a channel plugin id
    consecutive_failures  INTEGER NOT NULL DEFAULT 0,
    state                 TEXT    NOT NULL,               -- healthy, needs_attention or off
    last_error            TEXT,                           -- plain words, never a secret
    last_success_at       TEXT,
    last_attempt_at       TEXT,
    switched_off_at       TEXT
);

CREATE TABLE notification_rate_marks (
    channel_id        TEXT    NOT NULL,
    event_id          TEXT    NOT NULL,
    last_sent_at      TEXT    NOT NULL,
    suppressed_count  INTEGER NOT NULL DEFAULT 0,         -- sends held back since last_sent_at
    PRIMARY KEY (channel_id, event_id)
);

CREATE TABLE notification_settings (
    setting_key  TEXT NOT NULL PRIMARY KEY,
    value_json   TEXT NOT NULL,
    updated_at   TEXT NOT NULL
);

CREATE TABLE notifications (
    id                TEXT    NOT NULL PRIMARY KEY,   -- GUID
    event_id          TEXT    NOT NULL,               -- the event from the notification catalogue, e.g. backup.failed
    title             TEXT    NOT NULL,               -- one short line
    body              TEXT    NOT NULL,               -- a few lines; may name an item, so it is shown in the Dashboard only unless the administrator chooses otherwise
    group_key         TEXT    NOT NULL,               -- repeats of the same event and subject share a key
    occurrence_count  INTEGER NOT NULL DEFAULT 1,     -- how many times it happened inside the grouping window
    created_at        TEXT    NOT NULL,               -- ISO 8601 UTC
    updated_at        TEXT    NOT NULL,               -- ISO 8601 UTC; moves forward when a repeat is folded in
    read_at           TEXT                            -- ISO 8601 UTC; null while unread
);

CREATE TABLE nsfw_session_unlocks (
    session_id       BLOB NOT NULL PRIMARY KEY REFERENCES auth_sessions(id) ON DELETE CASCADE,
    profile_id       BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    method           TEXT NOT NULL CHECK (method IN ('pin', 'allowed')),
    unlocked_at      TEXT NOT NULL,
    last_activity_at TEXT NOT NULL,
    expires_at       TEXT
);

CREATE TABLE offline_progress (
    id BLOB NOT NULL PRIMARY KEY,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    device_id BLOB NOT NULL,
    fingerprint TEXT NOT NULL,
    candidate TEXT,
    applied_revision INTEGER,
    recorded_ticks INTEGER NOT NULL,
    UNIQUE(profile_id, asset_id, device_id, fingerprint)
);

CREATE TABLE offline_replaced_assets (
    asset_id BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE
);

CREATE TABLE offline_variants (
    id            BLOB NOT NULL PRIMARY KEY,
    asset_id      BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    owner_profile_id BLOB,
    owner_device_id  BLOB,
    profile_key   TEXT NOT NULL,
    source_hash   TEXT NOT NULL,
    display_name  TEXT NOT NULL,
    status        TEXT NOT NULL,
    output_path   TEXT,
    file_size     INTEGER,
    container     TEXT,
    video_codec   TEXT,
    audio_codec   TEXT,
    width         INTEGER,
    height        INTEGER,
    bitrate_kbps  INTEGER,
    created_at    TEXT NOT NULL,
    expires_at    TEXT
);

CREATE TABLE onboarding_restore_operations (
    id BLOB NOT NULL PRIMARY KEY,
    workflow_version INTEGER NOT NULL REFERENCES onboarding_workflows(workflow_version) ON DELETE CASCADE,
    archive_path TEXT NOT NULL,
    original_file_name TEXT NOT NULL,
    status TEXT NOT NULL CHECK (status IN ('inspected', 'scheduled', 'applied', 'failed', 'cancelled')),
    manifest_version TEXT NOT NULL,
    database_epoch TEXT NOT NULL,
    summary_json TEXT NOT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE onboarding_sessions (
    id BLOB NOT NULL PRIMARY KEY,
    workflow_version INTEGER NOT NULL REFERENCES onboarding_workflows(workflow_version) ON DELETE CASCADE,
    token_hash TEXT NOT NULL UNIQUE,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    last_used_at TEXT NOT NULL,
    revoked_at TEXT
);

CREATE TABLE onboarding_steps (
    workflow_version INTEGER NOT NULL REFERENCES onboarding_workflows(workflow_version) ON DELETE CASCADE,
    step_key TEXT NOT NULL,
    status TEXT NOT NULL CHECK (status IN ('not_started', 'in_progress', 'passed', 'deferred', 'blocked')),
    detail TEXT,
    repair_target TEXT,
    completed_at TEXT,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (workflow_version, step_key)
);

CREATE TABLE onboarding_workflows (
    workflow_version INTEGER NOT NULL PRIMARY KEY,
    state TEXT NOT NULL CHECK (state IN ('in_progress', 'complete')),
    current_step TEXT NOT NULL,
    administrator_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    revision INTEGER NOT NULL DEFAULT 0,
    completed_at TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE password_recovery_codes (
    id          BLOB NOT NULL PRIMARY KEY,
    account_id  BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    code_hash   TEXT NOT NULL,
    created_at  TEXT NOT NULL,
    expires_at  TEXT NOT NULL,
    consumed_at TEXT,
    UNIQUE(account_id, code_hash)
);

CREATE TABLE person_aliases (
    pseudonym_person_id BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    real_person_id      BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    PRIMARY KEY (pseudonym_person_id, real_person_id)
);

CREATE TABLE person_group_members (
    group_id    BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    member_id   BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    start_date  TEXT,   -- ISO-8601 date when member joined (from Wikidata P580 qualifier)
    end_date    TEXT,   -- ISO-8601 date when member left (from Wikidata P582 qualifier)
    PRIMARY KEY (group_id, member_id)
);

CREATE TABLE person_media_links (
    media_asset_id  BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    person_id       BLOB NOT NULL REFERENCES persons(id)       ON DELETE CASCADE,
    role            TEXT NOT NULL,
    PRIMARY KEY (media_asset_id, person_id, role)
);

CREATE TABLE person_roles (
    person_id BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    role      TEXT NOT NULL CHECK (role IN (
                  'Author','Narrator','Director',
                  'Actor','Voice Actor','Composer',
                  'Artist','Performer','Screenwriter')),
    PRIMARY KEY (person_id, role)
);

CREATE TABLE personal_activity (
    id                   BLOB NOT NULL PRIMARY KEY,
    profile_id           BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    kind                 TEXT NOT NULL CHECK (kind IN ('watch', 'listen', 'read', 'my_list')),
    telemetry_session_id BLOB UNIQUE,         -- the playback session this row follows; makes repeated writes idempotent (no foreign key)
    music_session_id     BLOB,                -- shared by the songs of one music session (30 minutes of quiet or a different activity ends it)
    started_at           TEXT NOT NULL,       -- ISO 8601 UTC
    ended_at             TEXT,                -- ISO 8601 UTC; the last time the session was seen while it is still open
    played_seconds       INTEGER NOT NULL DEFAULT 0,
    progress_pct         REAL,                -- the furthest point reached, 0 to 100
    finished             INTEGER NOT NULL DEFAULT 0 CHECK (finished IN (0, 1)),
    device_name          TEXT,
    device_kind          TEXT,
    work_id              BLOB,                -- snapshot: no foreign key, must survive deletion
    asset_id             BLOB,                -- snapshot: no foreign key, must survive deletion
    media_type           TEXT NOT NULL,
    title                TEXT NOT NULL,
    subtitle             TEXT,                -- episode label ("S2 E4 - Name"), author or artist
    parent_title         TEXT,                -- album
    year                 INTEGER,
    artwork_key          TEXT                 -- personal_activity_artwork.key (no foreign key)
);

CREATE TABLE personal_activity_artwork (
    key          TEXT NOT NULL PRIMARY KEY,   -- stable hash of the source cover
    image        BLOB NOT NULL,
    content_type TEXT NOT NULL,
    width        INTEGER,
    height       INTEGER,
    created_at   TEXT NOT NULL
);

CREATE TABLE personal_status_commands (
    id BLOB PRIMARY KEY,
    profile_id BLOB NOT NULL,
    target_id BLOB NOT NULL,
    media_type TEXT NOT NULL,
    command TEXT NOT NULL,
    changed_at TEXT NOT NULL,
    snapshot_json TEXT NOT NULL,
    undone INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE persons (
    id                BLOB    NOT NULL PRIMARY KEY,  -- UUID
    name              TEXT    NOT NULL,
    wikidata_qid      TEXT,                          -- e.g. Q42
    headshot_url      TEXT,                          -- Wikimedia Commons image URL
    biography         TEXT,                          -- Wikidata entity description
    occupation        TEXT,                          -- Wikidata P106 (e.g. "Writer", "Actor")
    instagram         TEXT,                          -- Wikidata P2003 (Instagram handle)
    twitter           TEXT,                          -- Wikidata P2002 (Twitter/X handle)
    tiktok            TEXT,                          -- Wikidata P7085 (TikTok handle)
    mastodon          TEXT,                          -- Wikidata P4033 (Mastodon address)
    website           TEXT,                          -- Wikidata P856 (Official website URL)
    local_headshot_path TEXT,                        -- Path to locally cached headshot
    date_of_birth     TEXT,                          -- Wikidata P569
    date_of_death     TEXT,                          -- Wikidata P570
    place_of_birth    TEXT,                          -- Wikidata P19
    place_of_death    TEXT,                          -- Wikidata P20
    nationality       TEXT,                          -- Wikidata P27
    display_overrides_json TEXT,                     -- durable user presentation overrides
    is_pseudonym      INTEGER NOT NULL DEFAULT 0,    -- 1 = pen name / stage name
    created_at        TEXT    NOT NULL,              -- ISO-8601
    enriched_at       TEXT                           -- NULL = not yet enriched
, is_group INTEGER NOT NULL DEFAULT 0);

CREATE TABLE playback_inspection_cache (
    asset_id       BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_hash    TEXT NOT NULL,
    inspected_at   TEXT NOT NULL,
    file_size      INTEGER,
    duration_secs  REAL,
    container      TEXT,
    metadata_json  TEXT,
    PRIMARY KEY (asset_id, source_hash)
);

CREATE TABLE playback_segments (
    id            BLOB NOT NULL PRIMARY KEY,
    asset_id      BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    kind          TEXT NOT NULL,
    start_seconds REAL NOT NULL,
    end_seconds   REAL,
    confidence    REAL NOT NULL DEFAULT 0.0,
    source        TEXT NOT NULL,
    plugin_id     TEXT,
    is_skippable  INTEGER NOT NULL DEFAULT 1,
    review_status TEXT NOT NULL DEFAULT 'detected',
    created_at    TEXT NOT NULL,
    updated_at    TEXT NOT NULL
);

CREATE TABLE playback_telemetry_sessions (
    id BLOB NOT NULL PRIMARY KEY,
    player_session_id BLOB NOT NULL,
    authority_session_id BLOB,
    account_id BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    application_id BLOB REFERENCES applications(id) ON DELETE SET NULL,
    device_id BLOB REFERENCES client_devices(id) ON DELETE SET NULL,
    asset_id BLOB REFERENCES media_assets(id) ON DELETE SET NULL,
    library_id BLOB NOT NULL,
    media_type TEXT NOT NULL,
    feature_id TEXT NOT NULL CHECK(feature_id IN('read','watch','listen')),
    state TEXT NOT NULL CHECK(state IN('playing','paused','stopped','completed')),
    started_at TEXT NOT NULL,
    last_observed_at TEXT NOT NULL,
    ended_at TEXT,
    started_position_seconds REAL NOT NULL CHECK(started_position_seconds >= 0),
    last_position_seconds REAL NOT NULL CHECK(last_position_seconds >= 0),
    duration_seconds REAL CHECK(duration_seconds IS NULL OR duration_seconds >= 0),
    played_duration_seconds REAL NOT NULL DEFAULT 0 CHECK(played_duration_seconds >= 0),
    last_sequence INTEGER NOT NULL DEFAULT -1 CHECK(last_sequence >= -1),
    completion_reason TEXT CHECK(completion_reason IS NULL OR completion_reason IN('stopped','completed','replaced','takeover','stale','error')),
    delivery_mode TEXT CHECK(delivery_mode IS NULL OR delivery_mode IN('direct-play','remux','transcode','reader','offline','unknown')),
    container TEXT,
    video_codec TEXT,
    audio_codec TEXT,
    width INTEGER CHECK(width IS NULL OR width > 0),
    height INTEGER CHECK(height IS NULL OR height > 0),
    bitrate_kbps INTEGER CHECK(bitrate_kbps IS NULL OR bitrate_kbps > 0),
    connection_type TEXT CHECK(connection_type IS NULL OR connection_type IN('local','remote','unknown')),
    client_name TEXT,
    client_version TEXT,
    CHECK((ended_at IS NULL AND completion_reason IS NULL AND state IN('playing','paused'))
        OR (ended_at IS NOT NULL AND completion_reason IS NOT NULL AND state IN('stopped','completed')))
);

CREATE TABLE player_device_states (
    profile_id        BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    device_id         TEXT NOT NULL,
    client            TEXT NOT NULL,
    player_session_id BLOB,
    asset_id          BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    work_id           BLOB REFERENCES works(id) ON DELETE SET NULL,
    playback_state    TEXT NOT NULL CHECK (playback_state IN ('playing','paused','ended')),
    position_seconds  REAL NOT NULL DEFAULT 0 CHECK (position_seconds >= 0),
    duration_seconds  REAL CHECK (duration_seconds IS NULL OR duration_seconds >= 0),
    updated_at        TEXT NOT NULL,
    PRIMARY KEY (profile_id, device_id)
);

CREATE TABLE player_queue_items (
    id               BLOB NOT NULL PRIMARY KEY,
    profile_id       BLOB NOT NULL REFERENCES player_sessions(profile_id) ON DELETE CASCADE,
    position         INTEGER NOT NULL,
    work_id          BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id         BLOB REFERENCES media_assets(id) ON DELETE SET NULL,
    collection_id    BLOB REFERENCES collections(id) ON DELETE SET NULL,
    media_type       TEXT NOT NULL,
    title            TEXT NOT NULL,
    subtitle         TEXT,
    album            TEXT,
    author           TEXT,
    artist           TEXT,
    narrator         TEXT,
    series           TEXT,
    year             TEXT,
    content_rating   TEXT,
    season_number    TEXT,
    episode_number   TEXT,
    episode_title    TEXT,
    quality          TEXT,
    cover_url        TEXT,
    duration_seconds REAL,
    stream_url       TEXT,
    download_url     TEXT,
    added_at         TEXT NOT NULL,
    source_label     TEXT
);

CREATE TABLE player_sessions (
    profile_id            BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    session_id            BLOB NOT NULL,
    device_id             TEXT NOT NULL,
    client                TEXT NOT NULL,
    playback_state        TEXT NOT NULL DEFAULT 'stopped'
                          CHECK (playback_state IN ('stopped','playing','paused')),
    current_queue_item_id BLOB REFERENCES player_queue_items(id) ON DELETE SET NULL,
    position_seconds      REAL NOT NULL DEFAULT 0.0,
    duration_seconds      REAL,
    progress_pct          REAL NOT NULL DEFAULT 0.0,
    volume                REAL NOT NULL DEFAULT 0.8,
    is_muted              INTEGER NOT NULL DEFAULT 0 CHECK (is_muted IN (0, 1)),
    playback_rate         REAL NOT NULL DEFAULT 1.0,
    shuffle_enabled       INTEGER NOT NULL DEFAULT 0 CHECK (shuffle_enabled IN (0, 1)),
    repeat_mode           TEXT NOT NULL DEFAULT 'off'
                          CHECK (repeat_mode IN ('off','one','all')),
    source_label          TEXT,
    state_version         INTEGER NOT NULL DEFAULT 1,
    created_at            TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    updated_at            TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    last_heartbeat_at     TEXT
);

CREATE TABLE plugin_activity (
    id             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    occurred_at    TEXT    NOT NULL,   -- ISO 8601 UTC
    plugin_id      TEXT    NOT NULL,   -- the plugin's manifest id, or the metadata source's name
    plugin_version TEXT    NOT NULL,
    kind           TEXT    NOT NULL CHECK (kind IN ('run', 'failure', 'skipped', 'note')),
    reason         TEXT,               -- the cause of a failure or skip, one of the fixed words (service_unreachable, tool_missing, ...)
    item_id        BLOB,               -- the item it concerned, when there is one and it is not in a Vault section
    items_changed  INTEGER NOT NULL DEFAULT 0,
    summary        TEXT    NOT NULL,   -- one plain sentence
    detail         TEXT                -- a technical line, redacted of keys and personal paths
);

CREATE TABLE plugin_display_contributions (
    plugin_id     TEXT NOT NULL,                 -- the plugin's manifest id
    slot          TEXT NOT NULL,                 -- one of the fixed slot names
    subject_id    TEXT NOT NULL DEFAULT '',      -- the item it is about, or empty when it is not about one item
    key           TEXT NOT NULL,                 -- the plugin's own name for this contribution, so it can replace or withdraw it
    title         TEXT NULL,
    text          TEXT NOT NULL,
    icon          TEXT NULL,
    strength      INTEGER NOT NULL DEFAULT 0,    -- 0 to 100, how strongly the plugin suggests it
    from_local_ai INTEGER NOT NULL DEFAULT 0,    -- 1 when Local AI produced it, so the Library can mark it "AI"
    updated_at    TEXT NOT NULL,                 -- ISO 8601 UTC
    PRIMARY KEY (plugin_id, slot, subject_id, key)
);

CREATE TABLE plugin_event_cursors (
    plugin_id      TEXT    NOT NULL PRIMARY KEY,   -- the plugin's manifest id
    last_sequence  INTEGER NOT NULL,               -- the newest application_events.sequence already delivered
    updated_at     TEXT    NOT NULL                -- ISO 8601 UTC
);

CREATE TABLE plugin_library_limits (
    plugin_id  TEXT NOT NULL,   -- the plugin's manifest id, or the metadata source's name
    library_id TEXT NOT NULL,
    PRIMARY KEY (plugin_id, library_id)
);

CREATE TABLE "plugin_lore_entities" (
    id              BLOB PRIMARY KEY,
    source_id       BLOB NOT NULL REFERENCES plugin_lore_sources(id) ON DELETE CASCADE,
    universe_qid    TEXT NOT NULL,
    plugin_id       TEXT NOT NULL,
    external_key    TEXT NOT NULL,
    wikidata_qid    TEXT,
    label           TEXT NOT NULL,
    description     TEXT,
    entity_type     TEXT NOT NULL DEFAULT 'Unknown'
                        CHECK (entity_type IN ('Character', 'Location', 'Organization', 'Event', 'Object', 'Species', 'Concept', 'Unknown')),
    aliases_json    TEXT NOT NULL DEFAULT '[]',
    source_url      TEXT NOT NULL,
    confidence      REAL NOT NULL DEFAULT 0.0,
    evidence_json   TEXT NOT NULL DEFAULT '{}',
    created_at      TEXT NOT NULL,
    updated_at      TEXT NOT NULL,
    UNIQUE (source_id, external_key)
);

CREATE TABLE plugin_lore_relationships (
    id                   BLOB PRIMARY KEY,
    source_id            BLOB NOT NULL REFERENCES plugin_lore_sources(id) ON DELETE CASCADE,
    universe_qid         TEXT NOT NULL,
    plugin_id            TEXT NOT NULL,
    subject_external_key TEXT NOT NULL,
    subject_qid          TEXT,
    object_external_key  TEXT NOT NULL,
    object_qid           TEXT,
    relationship_type    TEXT NOT NULL,
    source_url           TEXT NOT NULL,
    confidence           REAL NOT NULL DEFAULT 0.0,
    evidence_json        TEXT NOT NULL DEFAULT '{}',
    created_at           TEXT NOT NULL,
    updated_at           TEXT NOT NULL,
    UNIQUE (source_id, subject_external_key, relationship_type, object_external_key)
);

CREATE TABLE plugin_lore_sources (
    id                  BLOB PRIMARY KEY,
    universe_qid        TEXT NOT NULL,
    plugin_id           TEXT NOT NULL,
    source_key          TEXT NOT NULL,
    source_name         TEXT NOT NULL,
    base_url            TEXT NOT NULL,
    api_url             TEXT NOT NULL,
    status              TEXT NOT NULL DEFAULT 'Pending'
                            CHECK (status IN ('Pending', 'Approved', 'Rejected')),
    confidence          REAL NOT NULL DEFAULT 0.0,
    evidence_json       TEXT NOT NULL DEFAULT '{}',
    license             TEXT,
    approved_at         TEXT,
    approved_by         TEXT,
    rejected_at         TEXT,
    last_discovered_at  TEXT,
    last_enriched_at    TEXT,
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL,
    UNIQUE (universe_qid, plugin_id, source_key)
);

CREATE TABLE plugin_outbox (
    id              BLOB NOT NULL PRIMARY KEY,
    plugin_id       TEXT NOT NULL,   -- the plugin's manifest id
    profile_id      BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    payload_json    TEXT NOT NULL,   -- what to send, written by the plugin, at most 64 KB
    created_at      TEXT NOT NULL,   -- ISO 8601 UTC
    attempts        INTEGER NOT NULL DEFAULT 0,
    next_attempt_at TEXT NOT NULL,   -- ISO 8601 UTC; the item is due when this has passed
    last_reason     TEXT NULL        -- the last failure word from the fixed list, or NULL
);

CREATE TABLE plugin_profile_connections (
    plugin_id         TEXT NOT NULL,   -- the plugin's manifest id
    profile_id        BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    credential_name   TEXT NOT NULL,   -- the personal credential's name from the plugin's declaration
    secret_ciphertext TEXT NOT NULL,   -- the value, protected with this machine's Data Protection key
    linked_at         TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (plugin_id, profile_id, credential_name)
);

CREATE TABLE plugin_records (
    plugin_id    TEXT    NOT NULL,   -- the plugin's manifest id
    collection   TEXT    NOT NULL,   -- the plugin's own grouping name, 1 to 128 printable characters
    record_key   TEXT    NOT NULL,   -- the key inside the collection, 1 to 128 printable characters
    value_json   TEXT    NOT NULL,   -- the record, a JSON document, at most 64 KB
    size_bytes   INTEGER NOT NULL,   -- UTF-8 size of value_json, so a plugin's total is a cheap sum
    updated_at   TEXT    NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (plugin_id, collection, record_key)
);

CREATE TABLE private_world_changes (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_hash TEXT NOT NULL,
    guide_id BLOB NOT NULL,
    operation_id BLOB NOT NULL,
    request_hash TEXT NOT NULL,
    revision INTEGER NOT NULL CHECK (revision > 0),
    accepted_at TEXT NOT NULL,
    reverses BLOB,
    character_id BLOB,
    craft_id BLOB,
    character_name TEXT,
    craft_name TEXT,
    craft_type TEXT,
    crew_role TEXT,
    citation TEXT,
    reveal_pct INTEGER CHECK (reveal_pct BETWEEN 1 AND 100), subject_type TEXT NOT NULL DEFAULT 'individual', relation TEXT NOT NULL DEFAULT 'Crew', illustration TEXT, replaces_operation TEXT, draft_origin TEXT,
    PRIMARY KEY (profile_id, work_id, operation_id),
    UNIQUE (profile_id, work_id, revision),
    UNIQUE (profile_id, work_id, reverses),
    CHECK (reverses IS NOT NULL OR (character_id IS NOT NULL AND craft_id IS NOT NULL
        AND character_name IS NOT NULL AND craft_name IS NOT NULL AND craft_type IS NOT NULL
        AND crew_role IS NOT NULL AND citation IS NOT NULL))
);

CREATE TABLE private_world_drafts (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    slot TEXT NOT NULL,
    version TEXT NOT NULL,
    state TEXT NOT NULL,
    expires INTEGER,
    PRIMARY KEY(profile_id,slot)
);

CREATE TABLE profile_admin_protections (
    profile_id         BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    is_enabled         INTEGER NOT NULL DEFAULT 0 CHECK (is_enabled IN (0, 1)),
    unlock_mode        TEXT NOT NULL DEFAULT 'FixedDuration'
        CHECK (unlock_mode IN ('FixedDuration','UntilProfileSwitch','LockOnLeave')),
    unlock_minutes     INTEGER,
    protection_version INTEGER NOT NULL DEFAULT 1 CHECK (protection_version > 0),
    updated_at         TEXT NOT NULL
);

CREATE TABLE profile_admin_unlocks (
    session_id BLOB NOT NULL PRIMARY KEY REFERENCES auth_sessions(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    protection_version INTEGER NOT NULL,
    method TEXT NOT NULL,
    granted_at TEXT NOT NULL,
    expires_at TEXT
);

CREATE TABLE profile_collection_guides (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    source_work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    target_work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    note TEXT NOT NULL CHECK(length(note) BETWEEN 1 AND 500),
    enabled INTEGER NOT NULL CHECK(enabled IN (0, 1)),
    CHECK(source_work_id <> target_work_id),
    PRIMARY KEY(profile_id, collection_id, source_work_id, target_work_id)
);

CREATE TABLE profile_credentials (
    id                   BLOB NOT NULL PRIMARY KEY,
    profile_id           BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    credential_kind      TEXT NOT NULL CHECK (credential_kind = 'ProfilePin'),
    secret_hash          TEXT NOT NULL,
    hash_scheme          TEXT NOT NULL,
    hash_version         INTEGER NOT NULL,
    security_stamp       TEXT NOT NULL,
    failed_attempt_count INTEGER NOT NULL DEFAULT 0,
    locked_until         TEXT,
    created_at           TEXT NOT NULL,
    updated_at           TEXT NOT NULL,
    last_used_at         TEXT,
    UNIQUE(profile_id, credential_kind)
);

CREATE TABLE profile_document_tags (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    extra_id BLOB NOT NULL REFERENCES item_extras(id) ON DELETE CASCADE,
    name TEXT NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 64),
    name_key TEXT NOT NULL,
    PRIMARY KEY (profile_id, extra_id, name_key)
) WITHOUT ROWID;

CREATE TABLE profile_extras_settings (
    profile_id                 BLOB    NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    theme_music_enabled        INTEGER NOT NULL DEFAULT 0 CHECK (theme_music_enabled IN (0, 1)),
    digest_enabled             INTEGER NOT NULL DEFAULT 0 CHECK (digest_enabled IN (0, 1)),
    digest_copy_to_profile_id  BLOB    REFERENCES profiles(id) ON DELETE SET NULL,
    digest_enabled_at          TEXT,              -- ISO 8601 UTC; when the digest was last switched on, so a new week is not built for a week before it was on
    updated_at                 TEXT    NOT NULL   -- ISO 8601 UTC
);

CREATE TABLE profile_grid_preferences (
    profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    grid_key    TEXT NOT NULL CHECK (grid_key IN ('watch', 'read', 'listen', 'my-list', 'liked')),
    sort        TEXT NOT NULL CHECK (sort IN ('added', 'title', 'year', 'played')),
    updated_at  TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (profile_id, grid_key)
);

CREATE TABLE profile_hero_plugin_switches (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    plugin_id  TEXT NOT NULL,
    updated_at TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (profile_id, plugin_id)
);

CREATE TABLE profile_hero_settings (
    profile_id     BLOB    NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    hero_enabled   INTEGER NOT NULL DEFAULT 1 CHECK (hero_enabled IN (0, 1)),
    slide_count    INTEGER NOT NULL DEFAULT 5 CHECK (slide_count BETWEEN 1 AND 5),
    allow_watch    INTEGER NOT NULL DEFAULT 1 CHECK (allow_watch IN (0, 1)),
    allow_read     INTEGER NOT NULL DEFAULT 1 CHECK (allow_read IN (0, 1)),
    allow_listen   INTEGER NOT NULL DEFAULT 1 CHECK (allow_listen IN (0, 1)),
    continued_only INTEGER NOT NULL DEFAULT 0 CHECK (continued_only IN (0, 1)),
    updated_at     TEXT    NOT NULL   -- ISO 8601 UTC
);

CREATE TABLE profile_home_exclusions (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    item_id BLOB NOT NULL,
    PRIMARY KEY (profile_id, item_id)
);

CREATE TABLE profile_notice_dismissals (
    profile_id   BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    notice_key   TEXT NOT NULL,   -- a known notice, for example needs-review or missing-tools
    fingerprint  TEXT NOT NULL,   -- what was true when it was dismissed (the review count, or the sorted missing tool ids)
    dismissed_at TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (profile_id, notice_key)
);

CREATE TABLE profile_nsfw_settings (
    profile_id            BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    access_mode           TEXT NOT NULL DEFAULT 'off' CHECK (access_mode IN ('off', 'pin', 'allowed')),
    idle_lock_minutes     INTEGER CHECK (idle_lock_minutes IS NULL OR idle_lock_minutes BETWEEN 0 AND 1440),
    changed_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    updated_at            TEXT NOT NULL
);

CREATE TABLE profile_person_preferences (
    profile_id       BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    person_id        BLOB NOT NULL REFERENCES persons(id) ON DELETE CASCADE,
    local_tags_json  TEXT,
    revision         INTEGER NOT NULL DEFAULT 0,
    updated_at       TEXT NOT NULL,
    PRIMARY KEY (profile_id, person_id)
);

CREATE TABLE profile_pinned_playlists (
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    pinned_at     TEXT NOT NULL,
    PRIMARY KEY (profile_id, collection_id)
);

CREATE TABLE profile_radio_settings (
    profile_id  BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    variety     TEXT NOT NULL DEFAULT 'Mixed' CHECK (variety IN ('Familiar', 'Mixed', 'Adventurous')),
    updated_at  TEXT NOT NULL                   -- ISO 8601 UTC
);

CREATE TABLE "profile_reactions" (
    profile_id   BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    entity_kind  TEXT NOT NULL CHECK(entity_kind IN ('Movie','TvShow','Book','Comic','Audiobook','Album','Song','Collection','Playlist')),
    entity_id    BLOB NOT NULL,
    reaction     TEXT NOT NULL CHECK(reaction IN ('Like','Dislike')),
    updated_at   TEXT NOT NULL,
    PRIMARY KEY (profile_id, entity_kind, entity_id)
);

CREATE TABLE profile_release_choices (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    category TEXT NOT NULL CHECK(category IN ('topic','wish','cadence')),
    subject TEXT NOT NULL,
    choice TEXT NOT NULL,
    PRIMARY KEY(profile_id,category,subject)
);

CREATE TABLE profile_release_status (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    item_key TEXT NOT NULL,
    release_date TEXT,
    previous_date TEXT,
    available INTEGER NOT NULL,
    released INTEGER NOT NULL,
    alert TEXT,
    changed_at TEXT,
    PRIMARY KEY(profile_id,item_key)
);

CREATE TABLE profile_review_options (
    profile_id BLOB PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),
    day_goal INTEGER NOT NULL CHECK(day_goal BETWEEN 0 AND 366),
    title_goal INTEGER NOT NULL CHECK(title_goal BETWEEN 0 AND 100000)
);

CREATE TABLE profile_saved_items (
    profile_id   BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    entity_kind  TEXT NOT NULL CHECK(entity_kind IN ('Movie','TvShow','Book','Comic','Audiobook','Album','Song','Collection','Playlist')),
    entity_id    BLOB NOT NULL,
    saved_at     TEXT NOT NULL,
    position     INTEGER,
    PRIMARY KEY (profile_id, entity_kind, entity_id)
);

CREATE TABLE profile_sequence_preferences (
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    media_type    TEXT NOT NULL,
    container_key TEXT NOT NULL,
    show_missing  INTEGER NOT NULL,
    updated_at    TEXT NOT NULL,
    PRIMARY KEY (profile_id, media_type, container_key)
);

CREATE TABLE profile_show_playback_choices (
    profile_id         BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    show_id            BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    audio_language     TEXT,
    subtitle_language  TEXT,
    style_json         TEXT,
    updated_at         TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (profile_id, show_id)
);

CREATE TABLE profile_subtitle_offsets (
    profile_id  BLOB    NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id    BLOB    NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    offset_ms   INTEGER NOT NULL CHECK (offset_ms BETWEEN -120000 AND 120000),
    updated_at  TEXT    NOT NULL,       -- ISO 8601 UTC
    PRIMARY KEY (profile_id, asset_id)
);

CREATE TABLE profile_taste_overrides (
    profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    taste_group TEXT NOT NULL CHECK (taste_group IN ('genre', 'mood', 'era')),
    value       TEXT NOT NULL,   -- trimmed and lower-cased, the same way the taste profiler writes its keys
    action      TEXT NOT NULL CHECK (action IN ('removed', 'added')),
    created_at  TEXT NOT NULL,   -- ISO 8601 UTC
    PRIMARY KEY (profile_id, taste_group, value)
);

CREATE TABLE profile_track_names (
    profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id    BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    track_kind  TEXT NOT NULL CHECK (track_kind IN ('audio', 'subtitle')),
    track_key   TEXT NOT NULL,
    name        TEXT NOT NULL,
    updated_at  TEXT NOT NULL,          -- ISO 8601 UTC
    PRIMARY KEY (profile_id, asset_id, track_kind, track_key)
);

CREATE TABLE profile_view_policies (
    profile_id              BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    view_enabled            INTEGER NOT NULL DEFAULT 1 CHECK (view_enabled IN (0, 1)),
    access_shared_library   INTEGER NOT NULL DEFAULT 1 CHECK (access_shared_library IN (0, 1)),
    submit_to_shared_library INTEGER NOT NULL DEFAULT 1 CHECK (submit_to_shared_library IN (0, 1)),
    share_galleries         INTEGER NOT NULL DEFAULT 0 CHECK (share_galleries IN (0, 1)),
    documents_enabled       INTEGER NOT NULL DEFAULT 1 CHECK (documents_enabled IN (0, 1)),
    updated_at              TEXT NOT NULL
, photos_enabled INTEGER NOT NULL DEFAULT 1 CHECK (photos_enabled IN (0, 1)), personal_videos_enabled INTEGER NOT NULL DEFAULT 1 CHECK (personal_videos_enabled IN (0, 1)));

CREATE TABLE profile_view_preferences (
    profile_id              BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    last_scope_kind         TEXT CHECK (last_scope_kind IS NULL OR last_scope_kind IN ('shared', 'mine', 'profile')),
    last_scope_profile_id   BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    timeline_density        TEXT NOT NULL DEFAULT 'comfortable'
                                 CHECK (timeline_density IN ('compact', 'comfortable', 'relaxed')),
    viewer_info_open        INTEGER NOT NULL DEFAULT 1 CHECK (viewer_info_open IN (0, 1)),
    -- How the Documents list is ordered for this profile; NULL means the default order.
    documents_sort          TEXT CHECK (documents_sort IS NULL OR documents_sort IN ('added', 'document_date', 'title', 'correspondent')),
    updated_at              TEXT NOT NULL, documents_pictures_to_photos INTEGER NOT NULL DEFAULT 0 CHECK (documents_pictures_to_photos IN (0, 1)), built_in_map_only INTEGER NOT NULL DEFAULT 0 CHECK (built_in_map_only IN (0, 1)), read_words_in_photos INTEGER NOT NULL DEFAULT 0 CHECK (read_words_in_photos IN (0, 1)), recognize_people INTEGER NOT NULL DEFAULT 1 CHECK (recognize_people IN (0, 1)),
    CHECK ((last_scope_kind = 'profile' AND last_scope_profile_id IS NOT NULL)
        OR (last_scope_kind IS NULL OR last_scope_kind IN ('shared', 'mine'))
           AND last_scope_profile_id IS NULL)
);

CREATE TABLE profile_watch_together_settings (
    profile_id    BLOB    NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    allow_invites INTEGER NOT NULL DEFAULT 1 CHECK (allow_invites IN (0, 1)),
    kids_may_join INTEGER NOT NULL DEFAULT 0 CHECK (kids_may_join IN (0, 1)),
    updated_at    TEXT    NOT NULL   -- ISO 8601 UTC
, chat_card_agreed INTEGER NOT NULL DEFAULT 0 CHECK (chat_card_agreed IN (0, 1)));

CREATE TABLE profile_work_preferences (
    profile_id                 BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id                    BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    local_tags_json            TEXT,
    revision                   INTEGER NOT NULL DEFAULT 0,
    updated_at                 TEXT NOT NULL,
    PRIMARY KEY (profile_id, work_id)
);

CREATE TABLE profiles (
    id           BLOB NOT NULL PRIMARY KEY,  -- UUID
    display_name TEXT NOT NULL,
    avatar_color TEXT NOT NULL DEFAULT '#7C4DFF',
    avatar_image_path TEXT,
    avatar_icon  TEXT,
    role         TEXT NOT NULL DEFAULT 'RestrictedProfile'
                     CHECK (role IN ('Administrator', 'StandardUser', 'RestrictedProfile')),
    created_at   TEXT NOT NULL
, navigation_config TEXT
, household_id BLOB REFERENCES households(id), is_server_admin INTEGER NOT NULL DEFAULT 0 CHECK (is_server_admin IN (0, 1)), is_household_admin INTEGER NOT NULL DEFAULT 0 CHECK (is_household_admin IN (0, 1)), authorization_version INTEGER NOT NULL DEFAULT 1 CHECK (authorization_version > 0), sort_position INTEGER NOT NULL DEFAULT 0 CHECK (sort_position >= 0));

CREATE TABLE provider_config (
    provider_id BLOB    NOT NULL REFERENCES metadata_providers(id) ON DELETE CASCADE,
    key         TEXT    NOT NULL,
    value       TEXT    NOT NULL,
    is_secret   INTEGER NOT NULL DEFAULT 0,   -- BOOLEAN: marks credentials
    PRIMARY KEY (provider_id, key)
);

CREATE TABLE provider_connection_checks (
    provider_name    TEXT NOT NULL PRIMARY KEY,
    status           TEXT NOT NULL,
    message          TEXT NOT NULL,
    checked_at       TEXT NOT NULL,
    response_time_ms INTEGER
);

CREATE TABLE provider_health (
    provider_id          TEXT NOT NULL PRIMARY KEY,
    status               TEXT NOT NULL DEFAULT 'Healthy',
    consecutive_failures INTEGER NOT NULL DEFAULT 0,
    last_check_at        TEXT,
    last_success_at      TEXT,
    last_failure_at      TEXT,
    last_failure_reason  TEXT,
    next_check_at        TEXT,
    down_since           TEXT
);

CREATE TABLE provider_response_cache (
    cache_key     TEXT NOT NULL PRIMARY KEY,
    provider_id   TEXT NOT NULL,
    query_hash    TEXT NOT NULL,
    response_json TEXT NOT NULL,
    etag          TEXT,
    fetched_at    TEXT NOT NULL,
    expires_at    TEXT NOT NULL
);

CREATE TABLE qid_labels (
    qid         TEXT NOT NULL PRIMARY KEY,
    label       TEXT NOT NULL,
    description TEXT,
    entity_type TEXT,
    fetched_at  TEXT NOT NULL,
    updated_at  TEXT NOT NULL
);

CREATE TABLE reader_deliveries (
    device_id BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    document TEXT NOT NULL,
    asset_id BLOB NOT NULL,
    content_hash TEXT NOT NULL,
    full_hash TEXT NOT NULL,
    confirmed_revision INTEGER NOT NULL DEFAULT 0,
    last_point TEXT,
    pending_receipt BLOB, source_full_hash TEXT, locator_mapping TEXT NOT NULL DEFAULT 'original'
    CHECK(locator_mapping IN ('original','epub-same-spine-v1')),
    PRIMARY KEY(device_id, profile_id, document, asset_id, content_hash, full_hash)
);

CREATE TABLE reader_highlights (
    id             BLOB NOT NULL PRIMARY KEY,
    user_id        TEXT NOT NULL,
    asset_id       BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    chapter_index  INTEGER NOT NULL,
    start_offset   INTEGER NOT NULL,
    end_offset     INTEGER NOT NULL,
    cfi_range      TEXT,
    selected_text  TEXT NOT NULL,
    color          TEXT NOT NULL DEFAULT '#EAB308',
    note_text      TEXT,
    created_at     TEXT NOT NULL DEFAULT (datetime('now'))
, notebook TEXT, notebook_hash TEXT);

CREATE TABLE reader_shelf_assets (
    device_id BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    content_hash TEXT NOT NULL,
    PRIMARY KEY(device_id,profile_id,asset_id)
);

CREATE TABLE reader_shelf_collections (
    device_id BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    PRIMARY KEY(device_id,profile_id,collection_id)
);

CREATE TABLE reader_statistics (
    id                      BLOB NOT NULL PRIMARY KEY,
    user_id                 TEXT NOT NULL,
    asset_id                BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    chapters_read           INTEGER NOT NULL DEFAULT 0,
    total_reading_time_secs INTEGER NOT NULL DEFAULT 0,
    words_read              INTEGER NOT NULL DEFAULT 0,
    sessions_count          INTEGER NOT NULL DEFAULT 0,
    avg_words_per_minute    REAL NOT NULL DEFAULT 0.0,
    last_session_at         TEXT,
    UNIQUE (user_id, asset_id)
);

CREATE TABLE readest_receipts (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    device_id BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    full_hash TEXT NOT NULL,
    item_id BLOB NOT NULL,
    identity_key TEXT NOT NULL,
    baseline TEXT,
    offered TEXT,
    version INTEGER NOT NULL DEFAULT 0, disposition TEXT NOT NULL DEFAULT 'active'
    CHECK(disposition IN ('active','remove','removed','restore')), review_json TEXT,
    UNIQUE(device_id, profile_id, asset_id, full_hash, identity_key),
    UNIQUE(device_id, profile_id, asset_id, full_hash, item_id)
);

CREATE TABLE reading_sync_pairs (
    book_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    audio_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    revision TEXT NOT NULL,
    duration_ms INTEGER NOT NULL DEFAULT 0,
    retry_at INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (book_id, audio_id)
);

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

CREATE TABLE recycle_bin_personal_state (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    content_hash TEXT NOT NULL,
    table_name   TEXT NOT NULL,
    row_json     TEXT NOT NULL,
    kept_at      TEXT NOT NULL
);

CREATE TABLE retail_match_candidates (
    id                    BLOB PRIMARY KEY,
    job_id                BLOB NOT NULL REFERENCES identity_jobs(id) ON DELETE CASCADE,
    provider_id           BLOB NOT NULL,
    provider_name         TEXT NOT NULL,
    provider_item_id      TEXT,
    rank                  INTEGER NOT NULL DEFAULT 0,
    title                 TEXT NOT NULL,
    creator               TEXT,
    year                  TEXT,
    score_total           REAL NOT NULL DEFAULT 0.0,
    score_breakdown_json  TEXT,
    bridge_ids_json       TEXT,
    description           TEXT,
    image_url             TEXT,
    outcome               TEXT NOT NULL DEFAULT 'Rejected',
    created_at            TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE review_queue (
    id               BLOB NOT NULL PRIMARY KEY,
    entity_id        BLOB NOT NULL,
    entity_type      TEXT NOT NULL,
    trigger          TEXT NOT NULL,
    status           TEXT NOT NULL DEFAULT 'Pending'
                         CHECK (status IN ('Pending', 'Resolved', 'Dismissed')),
    proposed_collection_id  TEXT,
    confidence_score REAL,
    candidates_json  TEXT,
    detail           TEXT,
    created_at       TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    resolved_at      TEXT,
    resolved_by      TEXT
, source_operation_id BLOB, source_capability_id TEXT, source_capability_sub_key TEXT, review_ready_at TEXT, automation_completed_at TEXT);

CREATE TABLE scheduled_task_runs (
    id              BLOB    NOT NULL PRIMARY KEY,
    task_key        TEXT    NOT NULL,   -- snake_case task key, for example vibe_tags
    plugin_id       TEXT    NULL,       -- set when the run belongs to a plugin
    started_at      TEXT    NOT NULL,   -- ISO 8601 UTC
    finished_at     TEXT    NULL,       -- ISO 8601 UTC; NULL while the run is going
    outcome         TEXT    NOT NULL,   -- running | succeeded | failed | skipped | interrupted
    items_processed INTEGER NULL,
    message         TEXT    NULL        -- plain-English result, failure message or skip reason
);

CREATE TABLE search_results_cache (
    entity_id    BLOB NOT NULL PRIMARY KEY,
    results_json TEXT NOT NULL,
    searched_at  TEXT NOT NULL
);

CREATE TABLE "series_manifest_hydrations" (
    series_qid            TEXT NOT NULL,
    collection_id         BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    series_label          TEXT,
    manifest_source       TEXT NOT NULL DEFAULT 'Tuvima.Wikidata',
    manifest_version      TEXT,
    manifest_hash         TEXT,
    known_item_qids_hash  TEXT,
    warnings_json         TEXT NOT NULL DEFAULT '[]',
    api_metadata_json     TEXT NOT NULL DEFAULT '{}',
    last_hydrated_at      TEXT NOT NULL,
    created_at            TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at            TEXT NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (collection_id, series_qid)
);

CREATE TABLE series_manifest_items (
    id                          BLOB PRIMARY KEY,
    collection_id               BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    series_qid                  TEXT NOT NULL,
    item_qid                    TEXT NOT NULL,
    item_label                  TEXT,
    item_description            TEXT,
    media_type                  TEXT,
    media_kind                  TEXT,
    instance_of_qids_json       TEXT NOT NULL DEFAULT '[]',
    raw_ordinal                 TEXT,
    parsed_ordinal              REAL,
    ordinal_scope_qid           TEXT,
    sort_order                  REAL,
    publication_date            TEXT,
    duration                    TEXT,
    previous_qid                TEXT,
    next_qid                    TEXT,
    parent_collection_qid       TEXT,
    parent_collection_label     TEXT,
    is_collection               INTEGER NOT NULL DEFAULT 0,
    is_expanded_from_collection INTEGER NOT NULL DEFAULT 0,
    membership_scope            TEXT NOT NULL DEFAULT 'MainSequence'
        CHECK (membership_scope IN ('MainSequence','Supplementary','CollectedContent','BroaderContext','Unpositioned')),
    source_properties_json      TEXT NOT NULL DEFAULT '[]',
    relationships_json          TEXT NOT NULL DEFAULT '[]',
    order_source                TEXT NOT NULL,
    ownership_state             TEXT NOT NULL DEFAULT 'Missing'
        CHECK (ownership_state IN ('Owned','Missing','Provisional','Ambiguous')),
    linked_work_id              BLOB REFERENCES works(id) ON DELETE SET NULL,
    last_hydrated_at            TEXT NOT NULL,
    created_at                  TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at                  TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE(collection_id, item_qid)
);

CREATE TABLE series_members (
    series_qid TEXT NOT NULL,
    work_qid   TEXT NOT NULL,
    work_label TEXT,
    position   TEXT,
    owned      INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (series_qid, work_qid)
);

CREATE TABLE service_credentials (
    id           BLOB NOT NULL PRIMARY KEY,
    purpose      TEXT NOT NULL,
    key_id       TEXT NOT NULL UNIQUE,
    token_hash   TEXT NOT NULL UNIQUE,
    created_at   TEXT NOT NULL,
    last_used_at TEXT,
    revoked_at   TEXT
);

CREATE TABLE setup_codes (
    id BLOB NOT NULL PRIMARY KEY,
    code_hash TEXT NOT NULL,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    failed_attempts INTEGER NOT NULL DEFAULT 0,
    consumed_at TEXT,
    invalidated_at TEXT
);

CREATE TABLE song_fingerprints (
    work_id              BLOB    NOT NULL PRIMARY KEY REFERENCES works(id) ON DELETE CASCADE,
    fingerprint_version  INTEGER NOT NULL,
    tags_json            TEXT    NOT NULL,
    sound_vector         BLOB,
    sound_analyser       TEXT,
    analysed_at          TEXT    NOT NULL       -- ISO 8601 UTC
);

CREATE TABLE storage_metadata (
    key   TEXT NOT NULL PRIMARY KEY,
    value TEXT NOT NULL
);

CREATE TABLE subtitle_index_assets (
    asset_id             BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE,
    state                TEXT NOT NULL CHECK (state IN ('Done', 'Failed')),
    chapter_count        INTEGER NOT NULL DEFAULT 0,
    embedded_stream_count INTEGER NOT NULL DEFAULT 0,
    attempt_count        INTEGER NOT NULL DEFAULT 0,
    last_error           TEXT,
    next_retry_at        TEXT,
    probed_at            TEXT NOT NULL
);

CREATE TABLE subtitle_index_tracks (
    id                BLOB NOT NULL PRIMARY KEY,
    asset_id          BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_kind       TEXT NOT NULL CHECK (source_kind IN ('TextTrack', 'Embedded')),
    text_track_id     BLOB REFERENCES text_tracks(id) ON DELETE CASCADE,
    stream_index      INTEGER,
    language          TEXT NOT NULL DEFAULT 'und',
    state             TEXT NOT NULL CHECK (state IN ('Indexed', 'Failed')),
    source_stamp      TEXT NOT NULL,
    line_count        INTEGER NOT NULL DEFAULT 0,
    tag_count         INTEGER NOT NULL DEFAULT 0,
    entity_signature  TEXT,
    attempt_count     INTEGER NOT NULL DEFAULT 0,
    last_error        TEXT,
    next_retry_at     TEXT,
    indexed_at        TEXT NOT NULL,
    tagged_at         TEXT
, lens_source_hash TEXT);

CREATE TABLE subtitle_lines (
    track_id    BLOB NOT NULL REFERENCES subtitle_index_tracks(id) ON DELETE CASCADE,
    line_index  INTEGER NOT NULL CHECK (line_index >= 0),
    start_ms    INTEGER NOT NULL CHECK (start_ms >= 0),
    end_ms      INTEGER NOT NULL CHECK (end_ms >= start_ms),
    text        TEXT NOT NULL,
    PRIMARY KEY (track_id, line_index)
);

CREATE TABLE subtitle_name_tags (
    track_id         BLOB NOT NULL REFERENCES subtitle_index_tracks(id) ON DELETE CASCADE,
    entity_id        BLOB NOT NULL REFERENCES fictional_entities(id) ON DELETE CASCADE,
    window_start_ms  INTEGER NOT NULL CHECK (window_start_ms >= 0),
    window_end_ms    INTEGER NOT NULL CHECK (window_end_ms >= window_start_ms),
    first_line_index INTEGER NOT NULL,
    last_line_index  INTEGER NOT NULL,
    mention_count    INTEGER NOT NULL CHECK (mention_count > 0),
    matched_text     TEXT NOT NULL,
    PRIMARY KEY (track_id, entity_id, window_start_ms)
);

CREATE TABLE system_activity (
    id           INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    occurred_at  TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    action_type  TEXT    NOT NULL,
    collection_name     TEXT,
    entity_id    BLOB,
    entity_type  TEXT,
    profile_id   BLOB,
    changes_json TEXT,
    detail       TEXT);

CREATE TABLE tags (
    id                  BLOB NOT NULL PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE COLLATE NOCASE,
    colour              TEXT,
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL
);

CREATE TABLE text_track_rejections (
    asset_id    BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    kind        TEXT NOT NULL CHECK(kind IN ('Lyrics','Subtitles')),
    provider    TEXT NOT NULL,
    source_id   TEXT NOT NULL,
    rejected_at TEXT NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (asset_id, kind, provider, source_id)
);

CREATE TABLE text_tracks (
    id                  BLOB PRIMARY KEY,
    asset_id            BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    kind                TEXT NOT NULL CHECK(kind IN ('Lyrics','Subtitles')),
    language            TEXT NOT NULL DEFAULT 'und',
    provider            TEXT NOT NULL,
    confidence          REAL NOT NULL DEFAULT 0,
    source_id           TEXT,
    source_url          TEXT,
    source_format       TEXT NOT NULL,
    normalized_format   TEXT NOT NULL,
    local_path          TEXT NOT NULL,
    sidecar_path        TEXT,
    timing_mode         TEXT NOT NULL DEFAULT 'Line',
    duration_match_score REAL,
    is_hearing_impaired INTEGER NOT NULL DEFAULT 0,
    is_preferred        INTEGER NOT NULL DEFAULT 0,
    is_user_owned       INTEGER NOT NULL DEFAULT 0,
    created_at          TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at          TEXT
);

CREATE TABLE transaction_log (
    id          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    event_type  TEXT    NOT NULL,
    entity_type TEXT    NOT NULL,
    entity_id   BLOB    NOT NULL,  -- UUID of affected entity
    timestamp   TEXT    NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE tuvima_id_link (
    id                    INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
    installation_id       TEXT    NOT NULL,
    server_id             TEXT,
    client_id             TEXT,
    server_name           TEXT,
    hostname              TEXT,
    plan_proof            TEXT,
    plan_proof_fetched_at TEXT,   -- ISO 8601 UTC
    key_thumbprint        TEXT,
    linked_at             TEXT,   -- ISO 8601 UTC
    dropped_by_tuvima_id_at TEXT, -- ISO 8601 UTC
    created_at            TEXT    NOT NULL   -- ISO 8601 UTC
);

CREATE TABLE tuvima_id_person_state (
    external_login_id     BLOB NOT NULL PRIMARY KEY REFERENCES account_external_logins(id) ON DELETE CASCADE,
    lapse_notice_shown_at TEXT
);

CREATE TABLE tuvima_id_sync (
    id                         INTEGER NOT NULL PRIMARY KEY CHECK (id = 1) REFERENCES tuvima_id_link(id) ON DELETE CASCADE,
    changes_cursor             TEXT,
    changes_checked_at         TEXT,
    suspended_reason           TEXT,
    suspended_at               TEXT,
    plan_proof_keys            TEXT,
    plan_proof_keys_fetched_at TEXT,
    plan_checked_at            TEXT,
    plan_refresh_requested     INTEGER NOT NULL DEFAULT 0,
    plan_proof_rejected_at     TEXT,
    latest_time_seen_at        TEXT
);

CREATE TABLE tv_episode_credits (
    work_id BLOB PRIMARY KEY REFERENCES works(id) ON DELETE CASCADE,
    show_work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    provider_episode_id TEXT NOT NULL,
    season INTEGER NOT NULL,
    episode INTEGER NOT NULL,
    credits_json TEXT NOT NULL
);

CREATE TABLE two_step_challenges (
    id              BLOB NOT NULL PRIMARY KEY,
    account_id      BLOB NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    token_hash      TEXT NOT NULL UNIQUE,
    ingress         TEXT NOT NULL,
    device_id       TEXT NOT NULL,
    device_name     TEXT NOT NULL,
    client          TEXT NOT NULL,
    security_stamp  TEXT NOT NULL DEFAULT '',
    failed_attempts INTEGER NOT NULL DEFAULT 0,
    created_at      TEXT NOT NULL,
    expires_at      TEXT NOT NULL,
    consumed_at     TEXT
);

CREATE TABLE ui_settings_cache (
    scope       TEXT NOT NULL PRIMARY KEY,
    settings    TEXT NOT NULL,
    cached_at   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE unmatched_assets (
    asset_id BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE,
    library_id TEXT NOT NULL,
    reason TEXT NOT NULL CHECK (reason IN ('no_match', 'no_youtube_id')),
    first_unmatched_at TEXT NOT NULL,
    last_tried_at TEXT NOT NULL,
    next_retry_at TEXT,
    kept_as_is INTEGER NOT NULL DEFAULT 0 CHECK (kept_as_is IN (0, 1)),
    kept_at TEXT
);

CREATE TABLE user_playback_settings (
    profile_id    BLOB NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    settings_json TEXT NOT NULL,
    updated_at    TEXT NOT NULL
);

CREATE TABLE user_states (
    revision INTEGER NOT NULL DEFAULT 0,
    user_id             BLOB NOT NULL,
    asset_id            BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    content_hash        TEXT,
    progress_pct        REAL NOT NULL DEFAULT 0.0,
    last_accessed       TEXT NOT NULL DEFAULT (datetime('now')),
    extended_properties TEXT, lens_previous_at TEXT, lens_returned_at TEXT,
    PRIMARY KEY (user_id, asset_id)
);

CREATE TABLE user_taste_profiles (
    user_id       BLOB NOT NULL PRIMARY KEY,
    profile_json  TEXT NOT NULL DEFAULT '{}',
    summary       TEXT,
    updated_at    TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE vault_activity (
    id         BLOB NOT NULL PRIMARY KEY,
    asset_id   BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    kind       TEXT NOT NULL CHECK (kind IN ('added', 'matched', 'unmatched', 'identified', 'failed')),
    file_name  TEXT NOT NULL,
    detail     TEXT NOT NULL,
    created_at TEXT NOT NULL
);

CREATE TABLE vault_artwork (
    id           BLOB NOT NULL PRIMARY KEY,
    owner_kind   TEXT NOT NULL CHECK (owner_kind IN ('asset', 'performer', 'studio')),
    owner_id     BLOB NOT NULL,
    artwork_kind TEXT NOT NULL CHECK (artwork_kind IN ('cover', 'thumbnail', 'portrait', 'logo', 'still')),
    file_path    TEXT NOT NULL,
    content_hash TEXT,
    width        INTEGER,
    height       INTEGER,
    source       TEXT,
    created_at   TEXT NOT NULL
);

CREATE TABLE vault_asset_performers (
    asset_id     BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    performer_id BLOB NOT NULL REFERENCES vault_performers(id) ON DELETE CASCADE,
    PRIMARY KEY (asset_id, performer_id)
);

CREATE TABLE vault_asset_studios (
    asset_id  BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    studio_id BLOB NOT NULL REFERENCES vault_studios(id) ON DELETE CASCADE,
    PRIMARY KEY (asset_id, studio_id)
);

CREATE TABLE vault_asset_tags (
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    tag_id   BLOB NOT NULL REFERENCES vault_tags(id) ON DELETE CASCADE,
    PRIMARY KEY (asset_id, tag_id)
);

CREATE TABLE vault_field_sources (
    asset_id    BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    field       TEXT NOT NULL CHECK (field IN ('title', 'description', 'release_date', 'cover', 'studio', 'performers', 'tags')),
    server_id   TEXT NOT NULL,
    record_id   TEXT NOT NULL,
    matched_by  TEXT NOT NULL CHECK (matched_by IN ('fingerprint', 'product_code', 'title', 'identify')),
    applied_via TEXT NOT NULL CHECK (applied_via IN ('automatic', 'identify')),
    language    TEXT,
    applied_at  TEXT NOT NULL,
    PRIMARY KEY (asset_id, field)
);

CREATE TABLE vault_file_fingerprints (
    asset_id    BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    algorithm   TEXT NOT NULL CHECK (algorithm IN ('OSHASH', 'MD5', 'PHASH')),
    hash        TEXT NOT NULL,
    file_size   INTEGER NOT NULL,
    computed_at TEXT NOT NULL,
    PRIMARY KEY (asset_id, algorithm)
);

CREATE TABLE vault_galleries (
    id                    BLOB NOT NULL PRIMARY KEY,
    library_id            BLOB NOT NULL REFERENCES vault_image_libraries(library_id) ON DELETE CASCADE,
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    name                  TEXT NOT NULL,
    description           TEXT,
    gallery_kind          TEXT NOT NULL CHECK (gallery_kind IN ('manual', 'smart')),
    smart_rule_json       TEXT CHECK (smart_rule_json IS NULL OR json_valid(smart_rule_json)),
    cover_item_id         BLOB REFERENCES local_items(id) ON DELETE SET NULL,
    sort_order            INTEGER NOT NULL DEFAULT 0,
    created_at            TEXT NOT NULL,
    updated_at            TEXT NOT NULL,
    CHECK ((gallery_kind = 'manual' AND smart_rule_json IS NULL)
        OR (gallery_kind = 'smart' AND smart_rule_json IS NOT NULL))
);

CREATE TABLE vault_gallery_items (
    gallery_id BLOB NOT NULL REFERENCES vault_galleries(id) ON DELETE CASCADE,
    item_id    BLOB NOT NULL REFERENCES vault_image_items(item_id) ON DELETE CASCADE,
    position   INTEGER NOT NULL DEFAULT 0,
    added_at   TEXT NOT NULL,
    PRIMARY KEY (gallery_id, item_id)
);

CREATE TABLE vault_image_folders (
    id         BLOB NOT NULL PRIMARY KEY,
    library_id BLOB NOT NULL REFERENCES vault_image_libraries(library_id) ON DELETE CASCADE,
    name       TEXT NOT NULL,
    folder_key TEXT NOT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE (library_id, folder_key)
);

CREATE TABLE vault_image_items (
    item_id          BLOB NOT NULL PRIMARY KEY REFERENCES local_items(id) ON DELETE CASCADE,
    library_id       BLOB NOT NULL REFERENCES vault_image_libraries(library_id) ON DELETE CASCADE,
    folder_id        BLOB REFERENCES vault_image_folders(id) ON DELETE SET NULL,
    recycle_entries  TEXT CHECK (recycle_entries IS NULL OR json_valid(recycle_entries)),
    added_at         TEXT NOT NULL
);

CREATE TABLE vault_image_libraries (
    library_id       BLOB NOT NULL PRIMARY KEY,
    vault_library_id TEXT NOT NULL UNIQUE COLLATE NOCASE REFERENCES vault_libraries(library_id) ON DELETE CASCADE,
    created_at       TEXT NOT NULL
);

CREATE TABLE vault_image_tags (
    item_id  BLOB NOT NULL REFERENCES vault_image_items(item_id) ON DELETE CASCADE,
    tag_id   BLOB NOT NULL REFERENCES vault_tags(id) ON DELETE CASCADE,
    added_at TEXT NOT NULL,
    PRIMARY KEY (item_id, tag_id)
);

CREATE TABLE vault_libraries (
    library_id            TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
    lookup_source         TEXT NOT NULL DEFAULT 'none' CHECK (lookup_source IN ('none', 'stash_box')),
    lookup_server_id      TEXT,
    adults_confirmed_at   TEXT NOT NULL,   -- D34: the administrator confirmed everyone who can unlock it is an adult and the content is lawful
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at            TEXT NOT NULL,
    updated_at            TEXT NOT NULL
);

CREATE TABLE vault_matches (
    asset_id    BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE,
    server_id   TEXT NOT NULL,
    record_id   TEXT NOT NULL,
    matched_by  TEXT NOT NULL CHECK (matched_by IN ('fingerprint', 'product_code', 'title', 'identify')),
    applied_via TEXT NOT NULL CHECK (applied_via IN ('automatic', 'identify')),
    matched_at  TEXT NOT NULL
);

CREATE TABLE vault_move_items (
    id             BLOB NOT NULL PRIMARY KEY,
    move_id        BLOB NOT NULL REFERENCES vault_moves(id) ON DELETE CASCADE,
    position       INTEGER NOT NULL,
    work_id        BLOB,
    asset_id       BLOB,
    new_asset_id   BLOB,
    source_path    TEXT NOT NULL,
    final_name     TEXT NOT NULL,
    size_bytes     INTEGER NOT NULL DEFAULT 0,
    content_hash   TEXT,
    files_json     TEXT,
    snapshot_json  TEXT,
    original_left  INTEGER NOT NULL DEFAULT 0 CHECK (original_left IN (0, 1)),
    state          TEXT NOT NULL CHECK (state IN ('planned', 'copied', 'retired', 'published', 'done', 'skipped', 'failed')),
    reason         TEXT,
    updated_at     TEXT NOT NULL
);

CREATE TABLE vault_moves (
    id                         BLOB NOT NULL PRIMARY KEY,
    direction                  TEXT NOT NULL CHECK (direction IN ('in', 'out')),
    kind_key                   TEXT NOT NULL,
    source_library_id          TEXT NOT NULL COLLATE NOCASE,
    destination_library_id     TEXT NOT NULL COLLATE NOCASE,
    source_folder              TEXT NOT NULL,
    destination_folder         TEXT NOT NULL,
    remove_read_only_originals INTEGER NOT NULL DEFAULT 0 CHECK (remove_read_only_originals IN (0, 1)),
    state                      TEXT NOT NULL CHECK (state IN ('queued', 'running', 'done', 'attention', 'failed')),
    message                    TEXT,
    created_by_profile_id      BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at                 TEXT NOT NULL,
    updated_at                 TEXT NOT NULL
);

CREATE TABLE vault_performers (
    id         BLOB NOT NULL PRIMARY KEY,
    library_id TEXT NOT NULL REFERENCES vault_libraries(library_id) ON DELETE CASCADE,
    name       TEXT NOT NULL COLLATE NOCASE,
    sort_name  TEXT,
    source     TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE (library_id, name)
);

CREATE TABLE vault_section_grants (
    library_id            TEXT NOT NULL COLLATE NOCASE REFERENCES vault_libraries(library_id) ON DELETE CASCADE,
    profile_id            BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    created_at            TEXT NOT NULL,
    created_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    PRIMARY KEY (library_id, profile_id)
);

CREATE TABLE vault_studios (
    id         BLOB NOT NULL PRIMARY KEY,
    library_id TEXT NOT NULL REFERENCES vault_libraries(library_id) ON DELETE CASCADE,
    name       TEXT NOT NULL COLLATE NOCASE,
    source     TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE (library_id, name)
);

CREATE TABLE vault_tags (
    id         BLOB NOT NULL PRIMARY KEY,
    library_id TEXT NOT NULL REFERENCES vault_libraries(library_id) ON DELETE CASCADE,
    name       TEXT NOT NULL COLLATE NOCASE,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE (library_id, name)
);

CREATE TABLE view_devices (
    id                  BLOB NOT NULL PRIMARY KEY,
    personal_space_id   BLOB NOT NULL REFERENCES view_personal_spaces(id) ON DELETE CASCADE,
    source_id           BLOB REFERENCES view_sources(id) ON DELETE SET NULL,
    client_device_id    TEXT NOT NULL,
    name                TEXT NOT NULL,
    make                TEXT,
    model               TEXT,
    last_backup_at      TEXT,
    backup_state        TEXT NOT NULL DEFAULT 'unknown'
                            CHECK (backup_state IN ('unknown', 'idle', 'backing_up', 'complete', 'error')),
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL,
    UNIQUE (personal_space_id, client_device_id)
);

CREATE TABLE view_duplicate_groups (
    id                  BLOB NOT NULL PRIMARY KEY,
    scope_kind          TEXT NOT NULL CHECK (scope_kind IN ('personal', 'shared')),
    library_id          BLOB NOT NULL,             -- the space's or the Shared Library's library id
    content_hash        TEXT NOT NULL COLLATE NOCASE,
    copy_count          INTEGER NOT NULL CHECK (copy_count >= 2),
    state               TEXT NOT NULL CHECK (state IN ('open', 'dismissed')),
    first_found_at      TEXT NOT NULL,
    last_seen_at        TEXT NOT NULL,
    dismissed_at        TEXT,
    dismissed_by        BLOB,
    UNIQUE (library_id, content_hash)
);

CREATE TABLE view_face_rejections (
    face_id           BLOB NOT NULL REFERENCES view_faces(id) ON DELETE CASCADE,
    person_id         BLOB NOT NULL REFERENCES view_people(id) ON DELETE CASCADE,
    owner_profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    PRIMARY KEY (face_id, person_id)
);

CREATE TABLE view_face_scans (
    item_id           BLOB NOT NULL PRIMARY KEY REFERENCES local_items(id) ON DELETE CASCADE,
    owner_profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    scanned_at        TEXT NOT NULL,
    face_count        INTEGER NOT NULL,
    model             TEXT NOT NULL
);

CREATE TABLE view_faces (
    id                BLOB NOT NULL PRIMARY KEY,
    item_id           BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    owner_profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    person_id         BLOB REFERENCES view_people(id) ON DELETE SET NULL,
    -- The face box as fractions of the photo (0 to 1), so it fits any size of the picture.
    box_x             REAL NOT NULL,
    box_y             REAL NOT NULL,
    box_width         REAL NOT NULL,
    box_height        REAL NOT NULL,
    quality           REAL NOT NULL,
    -- A short list of numbers (little-endian 32-bit floats) that describes how the face looks; two looks of one person are close.
    embedding         BLOB NOT NULL,
    -- 1 once a person said "yes, this is them".
    confirmed         INTEGER NOT NULL DEFAULT 0 CHECK (confirmed IN (0, 1)),
    created_at        TEXT NOT NULL
);

CREATE TABLE view_galleries (
    id                  BLOB NOT NULL PRIMARY KEY,
    owner_profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    personal_space_id   BLOB NOT NULL REFERENCES view_personal_spaces(id) ON DELETE CASCADE,
    name                TEXT NOT NULL,
    description         TEXT,
    gallery_kind        TEXT NOT NULL CHECK (gallery_kind IN ('manual', 'smart')),
    smart_rule_json     TEXT CHECK (smart_rule_json IS NULL OR json_valid(smart_rule_json)),
    cover_item_id       BLOB REFERENCES local_items(id) ON DELETE SET NULL,
    soundtrack_playlist_id BLOB REFERENCES collections(id) ON DELETE SET NULL,
    sort_order          INTEGER NOT NULL DEFAULT 0,
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL,
    CHECK ((gallery_kind = 'manual' AND smart_rule_json IS NULL)
        OR (gallery_kind = 'smart' AND smart_rule_json IS NOT NULL))
);

CREATE TABLE view_gallery_items (
    gallery_id          BLOB NOT NULL REFERENCES view_galleries(id) ON DELETE CASCADE,
    item_id             BLOB NOT NULL REFERENCES local_items(id) ON DELETE CASCADE,
    position            INTEGER NOT NULL DEFAULT 0,
    added_at            TEXT NOT NULL,
    PRIMARY KEY (gallery_id, item_id)
);

CREATE TABLE view_gallery_shares (
    gallery_id          BLOB NOT NULL REFERENCES view_galleries(id) ON DELETE CASCADE,
    profile_id          BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    permission          TEXT NOT NULL DEFAULT 'view' CHECK (permission IN ('view', 'contribute')),
    shared_at           TEXT NOT NULL,
    PRIMARY KEY (gallery_id, profile_id)
);

CREATE TABLE view_intake_files (
    id                  BLOB NOT NULL PRIMARY KEY,
    content_kind        TEXT NOT NULL CHECK (content_kind IN ('photos', 'personal_videos')),
    scope_kind          TEXT NOT NULL CHECK (scope_kind IN ('personal', 'shared')),
    owner_profile_id    BLOB REFERENCES profiles(id) ON DELETE SET NULL, -- whose space the file is filed into; null for the Shared Library
    added_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL, -- who put it there (the uploader), when known
    original_name       TEXT NOT NULL,
    current_path        TEXT NOT NULL,             -- where the file is now: in the Import area or the Rejected area
    target_path         TEXT,                      -- while state = 'filing': where it is being moved to
    filed_path          TEXT,                      -- once filed: where it ended up
    group_key           TEXT,                      -- files filed together (RAW + JPEG + sidecar, Live Photo + video) share a key
    group_role          TEXT,                      -- the file's role in its group (primary, raw, jpeg, sidecar, live_photo_video)
    byte_size           INTEGER NOT NULL DEFAULT 0 CHECK (byte_size >= 0),
    content_hash        TEXT,
    state               TEXT NOT NULL CHECK (state IN ('waiting', 'filing', 'filed', 'duplicate', 'rejected', 'stray')),
    reason_code         TEXT,                      -- why a file was refused (damaged, empty, unsupported_type, ...)
    reason_text         TEXT,                      -- the same reason in plain words
    created_at          TEXT NOT NULL,             -- ISO 8601 UTC
    updated_at          TEXT NOT NULL,
    expires_at          TEXT                       -- a refused file is removed automatically after this time
);

CREATE TABLE view_people (
    id                BLOB NOT NULL PRIMARY KEY,
    owner_profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    -- NULL while the group is still unnamed ("Who's this?").
    name              TEXT,
    cover_face_id     BLOB,
    hidden            INTEGER NOT NULL DEFAULT 0 CHECK (hidden IN (0, 1)),
    created_at        TEXT NOT NULL,
    updated_at        TEXT NOT NULL
);

CREATE TABLE view_personal_spaces (
    id                  BLOB NOT NULL PRIMARY KEY,
    owner_profile_id    BLOB NOT NULL UNIQUE REFERENCES profiles(id) ON DELETE CASCADE,
    library_id          BLOB NOT NULL UNIQUE,
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL
);

CREATE TABLE view_shared_assets (
    item_id                BLOB NOT NULL PRIMARY KEY REFERENCES local_items(id) ON DELETE RESTRICT,
    origin_item_id         BLOB REFERENCES local_items(id) ON DELETE SET NULL,
    original_profile_id    BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    destination_kind       TEXT NOT NULL CHECK (destination_kind IN ('timeline', 'folder')),
    destination_label      TEXT,
    promoted_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    promoted_at            TEXT NOT NULL
);

CREATE TABLE view_shared_contribution_events (
    id               BLOB NOT NULL PRIMARY KEY,
    contribution_id  BLOB NOT NULL REFERENCES view_shared_contributions(id) ON DELETE CASCADE,
    actor_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    actor_name        TEXT NOT NULL,
    event_type        TEXT NOT NULL,
    detail            TEXT,
    occurred_at       TEXT NOT NULL
);

CREATE TABLE "view_shared_contribution_items" (
    id                  BLOB NOT NULL PRIMARY KEY,
    contribution_id     BLOB NOT NULL REFERENCES view_shared_contributions(id) ON DELETE CASCADE,
    item_id              BLOB REFERENCES local_items(id) ON DELETE SET NULL,
    original_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    original_profile_name TEXT NOT NULL,
    position            INTEGER NOT NULL,
    operation           TEXT NOT NULL CHECK (operation IN ('move', 'copy')),
    source_manifest_json TEXT NOT NULL CHECK (json_valid(source_manifest_json)),
    execution_state     TEXT NOT NULL CHECK (execution_state IN ('waiting', 'transferring', 'completed', 'cleanup_pending', 'needs_attention', 'failed')),
    error               TEXT,
    updated_at          TEXT NOT NULL,
    UNIQUE(contribution_id, item_id)
);

CREATE TABLE view_shared_contributions (
    id                         BLOB NOT NULL PRIMARY KEY,
    submitted_by_profile_id    BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    submitted_by_name          TEXT NOT NULL,
    status                     TEXT NOT NULL CHECK (status IN ('pending', 'accepted', 'declined', 'cancelled')),
    destination_kind           TEXT NOT NULL CHECK (destination_kind IN ('timeline', 'folder')),
    destination_label          TEXT,
    note                       TEXT,
    revision                   INTEGER NOT NULL DEFAULT 1 CHECK (revision > 0),
    idempotency_key            TEXT NOT NULL,
    submitted_at               TEXT NOT NULL,
    decided_at                 TEXT,
    decided_by_profile_id      BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    decided_by_name            TEXT,
    decision_reason            TEXT,
    updated_at                 TEXT NOT NULL,
    UNIQUE(submitted_by_profile_id, idempotency_key)
);

CREATE TABLE view_shared_library (
    household_id BLOB NOT NULL PRIMARY KEY REFERENCES households(id),
    library_id BLOB NOT NULL UNIQUE,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE "view_shared_transfers" (
    id                     BLOB NOT NULL PRIMARY KEY,
    item_id                BLOB REFERENCES local_items(id) ON DELETE SET NULL,
    contribution_item_id   BLOB REFERENCES view_shared_contribution_items(id) ON DELETE SET NULL,
    operation              TEXT NOT NULL CHECK (operation IN ('move', 'copy')),
    state                  TEXT NOT NULL CHECK (state IN ('planned', 'transferring', 'completed', 'cleanup_pending', 'failed')),
    source_manifest_json   TEXT NOT NULL CHECK (json_valid(source_manifest_json)),
    destination_manifest_json TEXT CHECK (destination_manifest_json IS NULL OR json_valid(destination_manifest_json)),
    error                  TEXT,
    created_at             TEXT NOT NULL,
    updated_at             TEXT NOT NULL,
    completed_at           TEXT,
    UNIQUE(item_id)
);

CREATE TABLE view_source_policies (
    source_id            BLOB NOT NULL PRIMARY KEY REFERENCES view_sources(id) ON DELETE CASCADE,
    include_in_timeline  INTEGER NOT NULL DEFAULT 0 CHECK (include_in_timeline IN (0, 1)),
    updated_at           TEXT NOT NULL
);

CREATE TABLE view_sources (
    id                  BLOB NOT NULL PRIMARY KEY,
    scope_kind          TEXT NOT NULL CHECK (scope_kind IN ('personal','shared')),
    personal_space_id   BLOB REFERENCES view_personal_spaces(id) ON DELETE CASCADE,
    library_id          BLOB NOT NULL,
    source_type         TEXT NOT NULL
                            CHECK (source_type IN ('folder', 'browser_upload', 'device_import',
                                                   'mobile_backup', 'network', 'other')),
    name                TEXT NOT NULL,
    source_key          TEXT,
    storage_mode        TEXT NOT NULL DEFAULT 'managed'
                            CHECK (storage_mode IN ('managed', 'linked')),
    relative_path       TEXT,
    external_path       TEXT,
    include_subdirectories INTEGER NOT NULL DEFAULT 1
                            CHECK (include_subdirectories IN (0, 1)),
    enabled             INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    last_activity_at    TEXT,
    created_at          TEXT NOT NULL,
    updated_at          TEXT NOT NULL, content_kind TEXT NOT NULL DEFAULT 'photos'
    CHECK (content_kind IN ('photos', 'personal_videos', 'documents')), added_by_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL, skipped_file_count INTEGER NOT NULL DEFAULT 0 CHECK (skipped_file_count >= 0), folder_reachable INTEGER NOT NULL DEFAULT 1 CHECK (folder_reachable IN (0, 1)),
    CHECK ((storage_mode = 'managed' AND relative_path IS NOT NULL AND external_path IS NULL)
        OR (storage_mode = 'linked' AND external_path IS NOT NULL AND relative_path IS NULL)),
    CHECK ((scope_kind = 'personal' AND personal_space_id IS NOT NULL)
        OR (scope_kind = 'shared' AND personal_space_id IS NULL))
);

CREATE TABLE view_storage_labels (
    personal_space_id BLOB NOT NULL PRIMARY KEY,
    label TEXT NOT NULL UNIQUE COLLATE NOCASE
);

CREATE TABLE view_tidy_jobs (
    id                  BLOB NOT NULL PRIMARY KEY,
    source_id           BLOB NOT NULL REFERENCES view_sources(id) ON DELETE CASCADE,
    trigger_kind        TEXT NOT NULL CHECK (trigger_kind IN ('now', 'scheduled')),
    state               TEXT NOT NULL CHECK (state IN ('running', 'completed', 'failed')),
    total_files         INTEGER NOT NULL DEFAULT 0 CHECK (total_files >= 0),
    moved_files         INTEGER NOT NULL DEFAULT 0 CHECK (moved_files >= 0),
    failed_files        INTEGER NOT NULL DEFAULT 0 CHECK (failed_files >= 0),
    message             TEXT,                      -- the plain sentence shown when the job finished or stopped
    started_by          BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL,
    finished_at         TEXT
);

CREATE TABLE view_tidy_moves (
    job_id              BLOB NOT NULL REFERENCES view_tidy_jobs(id) ON DELETE CASCADE,
    source_file_id      BLOB NOT NULL,             -- the file location row being renamed
    from_path           TEXT NOT NULL,
    to_path             TEXT NOT NULL,
    state               TEXT NOT NULL CHECK (state IN ('planned', 'moved', 'failed')),
    reason              TEXT,
    PRIMARY KEY (job_id, source_file_id)
);

CREATE TABLE view_tidy_schedules (
    source_id           BLOB NOT NULL PRIMARY KEY REFERENCES view_sources(id) ON DELETE CASCADE,
    created_at          TEXT NOT NULL
);

CREATE TABLE waiting_personal_state (
    id              BLOB NOT NULL PRIMARY KEY,
    restore_id      BLOB NOT NULL REFERENCES backup_restores(id) ON DELETE CASCADE,
    group_kind      TEXT NOT NULL CHECK (group_kind IN ('configuration', 'personal', 'correction', 'choice')),
    table_name      TEXT NOT NULL,
    profile_id      BLOB,
    is_withheld     INTEGER NOT NULL DEFAULT 0 CHECK (is_withheld IN (0, 1)),
    row_json        TEXT NOT NULL CHECK (json_valid(row_json)),
    titles_json     TEXT NOT NULL CHECK (json_valid(titles_json)),
    created_at      TEXT NOT NULL,
    last_checked_at TEXT
);

CREATE TABLE weekly_digest_dismissals (
    digest_id     BLOB NOT NULL REFERENCES weekly_digests(id) ON DELETE CASCADE,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    dismissed_at  TEXT NOT NULL,
    PRIMARY KEY (digest_id, profile_id)
);

CREATE TABLE weekly_digests (
    id            BLOB NOT NULL PRIMARY KEY,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    week_start    TEXT NOT NULL,
    generated_at  TEXT NOT NULL,       -- ISO 8601 UTC
    payload_json  TEXT NOT NULL,
    UNIQUE (profile_id, week_start)
);

CREATE TABLE wikidata_bridge_candidates (
    id                    BLOB PRIMARY KEY,
    job_id                BLOB NOT NULL REFERENCES identity_jobs(id) ON DELETE CASCADE,
    qid                   TEXT NOT NULL,
    label                 TEXT NOT NULL,
    description           TEXT,
    matched_by            TEXT NOT NULL,
    bridge_id_type        TEXT,
    is_exact_match        INTEGER NOT NULL DEFAULT 0,
    score_total           REAL NOT NULL DEFAULT 0.0,
    score_breakdown_json  TEXT,
    outcome               TEXT NOT NULL DEFAULT 'Rejected',
    created_at            TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE works (
    id                   BLOB    NOT NULL PRIMARY KEY,  -- UUID
    collection_id               BLOB    REFERENCES collections(id) ON DELETE SET NULL,
    media_type           TEXT    NOT NULL,              -- e.g. 'Movies', 'Books'

    -- Parent/child hierarchy
    work_kind            TEXT    NOT NULL DEFAULT 'standalone'
                                 CHECK (work_kind IN ('standalone','parent','child','catalog')),
    parent_work_id       BLOB    REFERENCES works(id) ON DELETE SET NULL,
    ordinal              INTEGER,                       -- track #, episode #, issue #, volume #
    ordinal_sort         REAL,                          -- decimal/disc-aware sequence sort value
    is_catalog_only      INTEGER NOT NULL DEFAULT 0,    -- 1 = no file in library yet
    external_identifiers TEXT,                          -- JSON: {"isbn_13":"...","tmdb_id":"..."}
    display_overrides_json TEXT,                        -- JSON: presentation-only aliases and sort/display overrides

    -- Parent key shadow column for indexed find-or-create lookups.
    -- Populated for parent Works only (work_kind = 'parent') as a normalized
    -- "key1|key2" string the HierarchyResolver uses to dedup albums, shows, and
    -- series before any QID is known. NULL on standalone/child/catalog rows.
    parent_key           TEXT,

    -- Ownership flag. 'Owned' = file is in the library;
    -- 'Unowned' = catalog-only row discovered from Wikidata or a retail
    -- provider but not yet ingested. Kept in sync with is_catalog_only.
    ownership            TEXT NOT NULL DEFAULT 'Owned'
, universe_mismatch INTEGER NOT NULL DEFAULT 0 CHECK (universe_mismatch IN (0, 1)), universe_mismatch_at TEXT, wikidata_status TEXT DEFAULT 'pending', wikidata_checked_at TEXT, wikidata_qid TEXT, curator_state TEXT, rejected_at TEXT, provisional_metadata_json TEXT, match_level TEXT DEFAULT 'work', wikidata_match_source TEXT, wikidata_match_locked INTEGER NOT NULL DEFAULT 0, wikidata_rejected_qids_json TEXT, ready_at TEXT, first_ready_at TEXT, placement_unmatched INTEGER NOT NULL DEFAULT 0 CHECK (placement_unmatched IN (0, 1)), series_placement_locked INTEGER NOT NULL DEFAULT 0);

CREATE VIRTUAL TABLE artwork_asset_search USING fts5(
    artwork_asset_id UNINDEXED,
    search_text,
    tokenize = 'trigram'
);

CREATE VIRTUAL TABLE local_item_search USING fts5(
    title,
    file_name,
    mime_type,
    media_kind,
    captured_at,
    device,
    location,
    document_text,
    tags,
    tokenize = 'unicode61 remove_diacritics 2'
);

CREATE VIRTUAL TABLE search_index USING fts5(
    entity_id UNINDEXED,
    title,
    original_title,
    alternate_titles,
    author,
    description,
    tokenize = 'trigram'
);

CREATE INDEX idx_account_external_logins_account
    ON account_external_logins(account_id);

CREATE INDEX idx_activity_run_items_group_title ON activity_run_items (group_title COLLATE NOCASE);

CREATE INDEX idx_activity_run_items_run ON activity_run_items (run_id, group_key);

CREATE INDEX idx_activity_run_items_title ON activity_run_items (title COLLATE NOCASE);

CREATE INDEX idx_activity_run_items_work ON activity_run_items (work_id);

CREATE INDEX idx_activity_runs_library_started ON activity_runs (library_id, started_at DESC);

CREATE INDEX idx_activity_runs_scan ON activity_runs (scan_id);

CREATE INDEX idx_activity_runs_started ON activity_runs (started_at DESC);

CREATE INDEX idx_activity_runs_status ON activity_runs (status, last_activity_at);

CREATE INDEX idx_adaptive_hls_packages_eviction
    ON adaptive_hls_packages(status, last_accessed);

CREATE INDEX idx_artwork_asset_context_facets
    ON artwork_asset_context(entity_type, media_type, year, role, provider, entity_id);

CREATE INDEX idx_artwork_asset_context_search
    ON artwork_asset_context(search_text COLLATE NOCASE);

CREATE INDEX idx_audiobook_bookmarks_global_work
    ON audiobook_bookmarks(work_id, created_at DESC)
    WHERE is_global = 1;

CREATE INDEX idx_audiobook_bookmarks_profile_work
    ON audiobook_bookmarks(profile_id, work_id, created_at DESC);

CREATE INDEX idx_audiobook_chapter_title_overrides_work
    ON audiobook_chapter_title_overrides(work_id, asset_id, chapter_index);

CREATE INDEX idx_audiobook_listen_history_profile_asset
    ON audiobook_listen_history(profile_id, asset_id, ended_at DESC);

CREATE INDEX idx_audiobook_listen_history_profile_work
    ON audiobook_listen_history(profile_id, work_id, ended_at DESC);

CREATE INDEX idx_auth_sessions_account_active
    ON auth_sessions(account_id, revoked_at, expires_at);

CREATE INDEX idx_authorization_audit_subject
    ON authorization_audit_events(subject_type, subject_id, occurred_at DESC);

CREATE INDEX idx_bridge_ids_entity
    ON bridge_ids(entity_id);

CREATE INDEX idx_bridge_ids_type_value
    ON bridge_ids(id_type, id_value);

CREATE INDEX idx_canonical_value_arrays_key_qid_entity
    ON canonical_value_arrays(key, value_qid, entity_id);

CREATE INDEX idx_canonical_value_arrays_key_value_entity
    ON canonical_value_arrays(key, value, entity_id);

CREATE INDEX idx_canonical_values_artwork_scored ON canonical_values (last_scored_at)
    WHERE key IN ('cover_state', 'cover_url', 'artwork_settled_at');

CREATE INDEX idx_canonical_values_key_value_entity
    ON canonical_values(key, value, entity_id);

CREATE INDEX idx_character_portraits_character
    ON character_portraits(fictional_entity_id);

CREATE UNIQUE INDEX idx_character_portraits_pair
    ON character_portraits(person_id, fictional_entity_id);

CREATE INDEX idx_character_portraits_person
    ON character_portraits(person_id);

CREATE INDEX idx_client_devices_profile_active
    ON client_devices(profile_id, revoked_at, last_seen_at DESC);

CREATE INDEX idx_client_tokens_device_active
    ON client_tokens(device_id, revoked_at, expires_at);

CREATE INDEX idx_client_tokens_family_active
    ON client_tokens(token_family_id, token_kind, revoked_at, expires_at);

CREATE INDEX idx_collection_items_collection_sort
    ON collection_items(collection_id, sort_order);

CREATE INDEX idx_collection_items_work
    ON collection_items(work_id);

CREATE INDEX idx_collection_list_entries_collection ON collection_list_entries(collection_id, position);

CREATE INDEX idx_collection_list_sources_due ON collection_list_sources(next_refresh_at) WHERE refresh <> 'never';

CREATE INDEX idx_collection_placements_collection_id
    ON collection_placements(collection_id);

CREATE INDEX idx_collection_placements_location
    ON collection_placements(location);

CREATE INDEX idx_collection_placements_profile ON collection_placements(profile_id) WHERE profile_id IS NOT NULL;

CREATE INDEX idx_collection_rel_collection_id
    ON collection_relationships(collection_id);

CREATE INDEX idx_collection_rel_type_qid
    ON collection_relationships(rel_type, rel_qid);

CREATE INDEX idx_collections_collection_type ON collections(collection_type);

CREATE UNIQUE INDEX idx_collections_one_universe_shelf
    ON collections(universe_qid)
    WHERE collection_type = 'Universe' AND universe_qid IS NOT NULL;

CREATE INDEX idx_collections_resolution ON collections(resolution);

CREATE INDEX idx_collections_rule_hash ON collections(rule_hash);

CREATE INDEX idx_collections_series_identity ON collections(wikidata_qid, media_type);

CREATE INDEX idx_collections_universe_qid ON collections(universe_qid);

CREATE INDEX idx_cva_key_qid
    ON canonical_value_arrays(key, value_qid);

CREATE INDEX idx_device_downloads_device_profile
    ON device_downloads(device_id, profile_id, stored_at);

CREATE INDEX idx_device_downloads_variant
    ON device_downloads(variant_id);

CREATE INDEX idx_device_pairing_expiry
    ON device_pairing_requests(status, expires_at);

CREATE INDEX idx_device_photo_downloads_device_profile
    ON device_photo_downloads(device_id, profile_id, stored_at);

CREATE INDEX idx_device_photo_downloads_item
    ON device_photo_downloads(item_id);

CREATE INDEX idx_editions_wikidata_qid ON editions(wikidata_qid);

CREATE INDEX idx_editions_work_id
    ON editions(work_id);

CREATE INDEX idx_encode_jobs_native_owner
    ON encode_jobs(owner_profile_id, owner_device_id, created_at);

CREATE INDEX idx_encode_jobs_status_schedule
    ON encode_jobs(status, scheduled_for, created_at);

CREATE INDEX idx_enrichment_refresh_schedule_due
    ON enrichment_refresh_schedule (status, next_due_at);

CREATE INDEX idx_entity_artwork_links_asset
    ON entity_artwork_links(artwork_asset_id);

CREATE INDEX idx_entity_artwork_links_entity_role
    ON entity_artwork_links(entity_id, entity_type, role, is_preferred DESC, sort_order);

CREATE INDEX idx_entity_assets_entity
    ON entity_assets(entity_id, entity_type);

CREATE INDEX idx_entity_assets_type
    ON entity_assets(entity_id, asset_type);

CREATE INDEX idx_entity_capability_states_entity
ON entity_capability_states(entity_id);

CREATE INDEX idx_entity_capability_states_status
ON entity_capability_states(capability_id, status, next_retry_at);

CREATE INDEX idx_entity_rel_context_work
    ON entity_relationships (context_work_qid);

CREATE INDEX idx_entity_rel_object
    ON entity_relationships (object_qid);

CREATE INDEX idx_entity_rel_qualifier_lookup
    ON entity_relationship_qualifiers (qualifier_type, value);

CREATE INDEX idx_entity_rel_qualifier_relationship
    ON entity_relationship_qualifiers (relationship_id);

CREATE INDEX idx_entity_rel_subject
    ON entity_relationships (subject_qid);

CREATE INDEX idx_events_entity ON entity_events(entity_id);

CREATE INDEX idx_events_entity_stage ON entity_events(entity_id, stage);

CREATE INDEX idx_events_entity_type ON entity_events(entity_type);

CREATE INDEX idx_events_occurred ON entity_events(occurred_at);

CREATE INDEX idx_events_provider ON entity_events(provider_id);

CREATE INDEX idx_events_type ON entity_events(event_type);

CREATE INDEX idx_excluded_source_files_library ON excluded_source_files(library_id);

CREATE INDEX idx_fewl_entity_work
    ON fictional_entity_work_links (entity_id, work_qid);

CREATE INDEX idx_fewl_work_qid
    ON fictional_entity_work_links (work_qid);

CREATE INDEX idx_fictional_entities_type
    ON fictional_entities (entity_sub_type);

CREATE INDEX idx_fictional_entities_universe
    ON fictional_entities (fictional_universe_qid);

CREATE INDEX idx_field_changes_entity ON entity_field_changes(entity_id);

CREATE INDEX idx_field_changes_event ON entity_field_changes(event_id);

CREATE INDEX idx_field_changes_field ON entity_field_changes(entity_id, field);

CREATE INDEX idx_file_hash_cache_sha256
    ON file_hash_cache(sha256);

CREATE INDEX idx_folder_kind_changes_source ON folder_kind_changes (source_id);

CREATE INDEX idx_folder_organise_log_old_path
  ON folder_organise_log(old_path COLLATE NOCASE);

CREATE INDEX idx_folder_organise_log_source
  ON folder_organise_log(source_id, at);

CREATE INDEX idx_household_message_recipients_profile ON household_message_recipients(profile_id);

CREATE INDEX idx_household_messages_expires ON household_messages(expires_at);

CREATE INDEX idx_identity_audit_profile_occurred
    ON identity_audit_events(profile_id, occurred_at DESC);

CREATE INDEX idx_identity_jobs_activity_latest
    ON identity_jobs(entity_id, updated_at, created_at);

CREATE INDEX idx_identity_jobs_entity_id ON identity_jobs (entity_id);

CREATE INDEX idx_identity_jobs_lease ON identity_jobs (state, lease_expires_at);

CREATE INDEX idx_identity_jobs_next_retry
    ON identity_jobs(next_retry_at) WHERE next_retry_at IS NOT NULL;

CREATE INDEX idx_identity_jobs_state ON identity_jobs (state);

CREATE INDEX idx_identity_jobs_updated_at ON identity_jobs (updated_at);

CREATE INDEX idx_image_cache_phash
    ON image_cache(phash) WHERE phash IS NOT NULL;

CREATE INDEX idx_import_uploads_state_last_piece ON import_uploads (state, last_piece_at);

CREATE INDEX idx_ingestion_log_media_asset ON ingestion_log(media_asset_id);

CREATE INDEX idx_ingestion_log_status
    ON ingestion_log(status);

CREATE INDEX idx_live_tv_channels_source_group ON live_tv_channels(source_id, group_name);

CREATE INDEX idx_live_tv_channels_source_order ON live_tv_channels(source_id, sort_order);

CREATE INDEX idx_live_tv_guide_channel_time ON live_tv_guide_entries(channel_id, starts_at);

CREATE INDEX idx_live_tv_guide_ends ON live_tv_guide_entries(ends_at);

CREATE INDEX idx_live_tv_guide_source_origin ON live_tv_guide_entries(source_id, origin);

CREATE INDEX idx_live_tv_recording_rules_status ON live_tv_recording_rules(status);

CREATE INDEX idx_live_tv_recordings_program ON live_tv_recordings(channel_id, program_key);

CREATE INDEX idx_live_tv_recordings_rule ON live_tv_recordings(rule_id, program_starts_at);

CREATE INDEX idx_live_tv_recordings_show ON live_tv_recordings(title_key, program_starts_at);

CREATE INDEX idx_live_tv_recordings_source_time ON live_tv_recordings(source_id, starts_at, ends_at);

CREATE INDEX idx_live_tv_recordings_status_start ON live_tv_recordings(status, starts_at);

CREATE UNIQUE INDEX idx_live_tv_sources_device ON live_tv_sources(device_id) WHERE device_id IS NOT NULL;

CREATE INDEX idx_live_tv_sources_next_refresh ON live_tv_sources(next_refresh_at) WHERE refresh_interval_minutes > 0;

CREATE INDEX idx_media_artwork_writeback_status
    ON media_artwork_writeback(status, updated_at);

CREATE INDEX idx_media_asset_coverage_work ON media_asset_coverage(work_id);

CREATE INDEX idx_media_assets_content_hash
    ON media_assets (content_hash);

CREATE INDEX idx_media_assets_derived_from
    ON media_assets (derived_from_asset_id) WHERE derived_from_asset_id IS NOT NULL;

CREATE INDEX idx_media_assets_edition_id
    ON media_assets (edition_id);

CREATE INDEX idx_media_assets_file_path_root
    ON media_assets (file_path_root COLLATE NOCASE);

CREATE INDEX idx_media_assets_library_id
    ON media_assets(library_id) WHERE library_id IS NOT NULL;

CREATE INDEX idx_media_assets_orphaned
    ON media_assets(is_orphaned) WHERE is_orphaned = 1;

CREATE INDEX idx_media_assets_presented
    ON media_assets(presented_at) WHERE presented_at IS NOT NULL;

CREATE INDEX idx_media_assets_status
    ON media_assets(status);

CREATE INDEX idx_media_operation_events_entity
ON media_operation_events(entity_id, occurred_at);

CREATE INDEX idx_media_operation_events_operation
ON media_operation_events(operation_id, occurred_at);

CREATE INDEX idx_media_operations_capability
ON media_operations(capability_id, status, next_retry_at);

CREATE INDEX idx_media_operations_entity
ON media_operations(entity_id);

CREATE INDEX idx_media_operations_lease
ON media_operations(status, lease_expires_at);

CREATE INDEX idx_media_operations_queue
ON media_operations(queue_name, status, priority, position_key);

CREATE INDEX idx_media_operations_source_path
ON media_operations(operation_type, source_path, status);

CREATE INDEX idx_media_operations_type_created ON media_operations (operation_type, created_at);

CREATE INDEX idx_media_operations_type_status ON media_operations (operation_type, status);

CREATE INDEX idx_media_versions_state_label ON media_versions(state, label);

CREATE INDEX idx_metadata_claims_claimed_at
    ON metadata_claims (claimed_at);

CREATE INDEX idx_metadata_claims_comic_character
    ON metadata_claims (provider_id, 'cv:' || substr(claim_value,1,instr(claim_value,'|')-1), entity_id)
    WHERE is_current=1 AND claim_key='comicvine_character';

CREATE INDEX idx_metadata_claims_current_lookup
    ON metadata_claims (entity_id, provider_id, claim_key, is_current);

CREATE INDEX idx_metadata_claims_entity_id
    ON metadata_claims (entity_id);

CREATE INDEX idx_metadata_claims_provider_id
    ON metadata_claims (provider_id);

CREATE INDEX idx_music_copy_reviews_first ON music_copy_reviews(first_asset_id);

CREATE INDEX idx_music_copy_reviews_second ON music_copy_reviews(second_asset_id);

CREATE INDEX idx_music_play_stats_profile_recent
    ON music_play_stats(profile_id, last_played_at DESC);

CREATE INDEX idx_nsfw_session_unlocks_profile ON nsfw_session_unlocks(profile_id);

CREATE INDEX idx_offline_variants_asset
    ON offline_variants(asset_id, status);

CREATE INDEX idx_offline_variants_native_owner
    ON offline_variants(asset_id, owner_profile_id, owner_device_id, created_at);

CREATE INDEX idx_onboarding_sessions_active
    ON onboarding_sessions(workflow_version, expires_at, revoked_at);

CREATE INDEX idx_person_aliases_real ON person_aliases (real_person_id);

CREATE INDEX idx_person_group_members_member
    ON person_group_members (member_id);

CREATE INDEX idx_person_media_links_asset
    ON person_media_links (media_asset_id);

CREATE INDEX idx_person_media_links_asset_role_person
    ON person_media_links(media_asset_id, role, person_id);

CREATE INDEX idx_person_media_links_person
    ON person_media_links(person_id);

CREATE INDEX idx_personal_activity_music_session ON personal_activity(music_session_id);

CREATE INDEX idx_personal_activity_profile_started ON personal_activity(profile_id, started_at DESC);

CREATE INDEX idx_personal_activity_profile_work ON personal_activity(profile_id, work_id);

CREATE INDEX idx_personal_activity_started ON personal_activity(started_at);

CREATE INDEX idx_persons_name
    ON persons (name);

CREATE INDEX idx_persons_name_nocase
    ON persons (name COLLATE NOCASE);

CREATE UNIQUE INDEX idx_persons_wikidata_qid
    ON persons (wikidata_qid) WHERE wikidata_qid IS NOT NULL;

CREATE INDEX idx_playback_segments_asset
    ON playback_segments(asset_id, kind, start_seconds);

CREATE INDEX idx_player_queue_items_profile_position
    ON player_queue_items(profile_id, position);

CREATE INDEX idx_player_sessions_heartbeat
    ON player_sessions(last_heartbeat_at);

CREATE INDEX idx_plugin_activity_plugin ON plugin_activity (plugin_id, id DESC);

CREATE INDEX idx_plugin_activity_time ON plugin_activity (occurred_at);

CREATE INDEX idx_plugin_display_slot ON plugin_display_contributions (slot, subject_id);

CREATE INDEX idx_plugin_lore_entities_qid
    ON plugin_lore_entities (wikidata_qid) WHERE wikidata_qid IS NOT NULL;

CREATE INDEX idx_plugin_lore_entities_universe
    ON plugin_lore_entities (universe_qid, entity_type);

CREATE INDEX idx_plugin_lore_relationships_universe
    ON plugin_lore_relationships (universe_qid, relationship_type);

CREATE INDEX idx_plugin_lore_sources_universe
    ON plugin_lore_sources (universe_qid, status);

CREATE INDEX idx_plugin_outbox_due ON plugin_outbox (plugin_id, next_attempt_at);

CREATE INDEX idx_prc_expires ON provider_response_cache (expires_at);

CREATE INDEX idx_prc_provider ON provider_response_cache (provider_id);

CREATE INDEX idx_profile_document_tags_extra ON profile_document_tags(extra_id);

CREATE INDEX idx_profile_person_preferences_person
    ON profile_person_preferences(person_id, profile_id);

CREATE INDEX idx_profile_pinned_playlists_collection ON profile_pinned_playlists(collection_id);

CREATE INDEX idx_profile_reactions_recent
    ON profile_reactions(profile_id, reaction, updated_at DESC);

CREATE INDEX idx_profile_saved_items_recent
    ON profile_saved_items(profile_id, saved_at DESC);

CREATE INDEX idx_profile_sequence_preferences_container
    ON profile_sequence_preferences(media_type, container_key, profile_id);

CREATE INDEX idx_profile_show_playback_choices_show ON profile_show_playback_choices(show_id);

CREATE INDEX idx_profile_work_preferences_work
    ON profile_work_preferences(work_id, profile_id);

CREATE INDEX idx_qid_labels_type ON qid_labels(entity_type);

CREATE INDEX idx_reader_highlights_user_asset
    ON reader_highlights (user_id, asset_id);

CREATE INDEX idx_recycle_bin_personal_state_hash ON recycle_bin_personal_state (content_hash);

CREATE INDEX idx_retail_candidates_job_id ON retail_match_candidates (job_id);

CREATE INDEX idx_retail_candidates_outcome ON retail_match_candidates (outcome);

CREATE INDEX idx_review_queue_entity_id
    ON review_queue (entity_id);

CREATE INDEX idx_review_queue_status
    ON review_queue (status);

CREATE INDEX idx_review_queue_status_entity_ready
    ON review_queue(status, entity_id, review_ready_at);

CREATE INDEX idx_series_manifest_hydrations_series_qid ON series_manifest_hydrations(series_qid);

CREATE INDEX idx_series_manifest_items_collection
    ON series_manifest_items(collection_id);

CREATE INDEX idx_series_manifest_items_item_qid
    ON series_manifest_items(item_qid);

CREATE INDEX idx_series_manifest_items_linked_work
    ON series_manifest_items(linked_work_id);

CREATE INDEX idx_series_manifest_items_ownership
    ON series_manifest_items(ownership_state);

CREATE INDEX idx_series_manifest_items_series_qid
    ON series_manifest_items(series_qid);

CREATE INDEX idx_series_members_series
    ON series_members(series_qid);

CREATE INDEX idx_setup_codes_active
    ON setup_codes(consumed_at, invalidated_at, expires_at);

CREATE INDEX idx_song_fingerprints_version ON song_fingerprints(fingerprint_version);

CREATE INDEX idx_subtitle_index_tracks_asset ON subtitle_index_tracks(asset_id);

CREATE INDEX idx_subtitle_index_tracks_text_track ON subtitle_index_tracks(text_track_id);

CREATE INDEX idx_subtitle_lines_time ON subtitle_lines(track_id, start_ms);

CREATE INDEX idx_subtitle_name_tags_entity ON subtitle_name_tags(entity_id);

CREATE INDEX idx_subtitle_name_tags_time ON subtitle_name_tags(track_id, window_start_ms);

CREATE INDEX idx_system_activity_action_type
    ON system_activity (action_type);

CREATE INDEX idx_system_activity_occurred_at
    ON system_activity (occurred_at);

CREATE INDEX idx_text_tracks_asset_kind
    ON text_tracks(asset_id, kind);

CREATE INDEX idx_text_tracks_preferred
    ON text_tracks(asset_id, kind, language, is_preferred);

CREATE INDEX idx_vault_activity_created ON vault_activity(created_at DESC);

CREATE INDEX idx_vault_artwork_owner ON vault_artwork(owner_kind, owner_id);

CREATE INDEX idx_vault_asset_performers_performer ON vault_asset_performers(performer_id);

CREATE INDEX idx_vault_asset_studios_studio ON vault_asset_studios(studio_id);

CREATE INDEX idx_vault_asset_tags_tag ON vault_asset_tags(tag_id);

CREATE INDEX idx_view_face_scans_owner ON view_face_scans(owner_profile_id);

CREATE INDEX idx_view_faces_item ON view_faces(item_id);

CREATE INDEX idx_view_faces_owner ON view_faces(owner_profile_id);

CREATE INDEX idx_view_faces_person ON view_faces(person_id);

CREATE INDEX idx_view_people_owner ON view_people(owner_profile_id);

CREATE INDEX idx_view_shared_contribution_events_batch
    ON view_shared_contribution_events(contribution_id, occurred_at, id);

CREATE INDEX idx_view_shared_contribution_items_batch
    ON view_shared_contribution_items(contribution_id, position);

CREATE INDEX idx_view_shared_contributions_review
    ON view_shared_contributions(status, submitted_at);

CREATE INDEX idx_view_shared_contributions_submitter
    ON view_shared_contributions(submitted_by_profile_id, submitted_at DESC);

CREATE INDEX idx_waiting_personal_state_created ON waiting_personal_state(created_at);

CREATE INDEX idx_waiting_personal_state_profile ON waiting_personal_state(profile_id);

CREATE INDEX idx_wikidata_candidates_job_id ON wikidata_bridge_candidates (job_id);

CREATE INDEX idx_wikidata_candidates_outcome ON wikidata_bridge_candidates (outcome);

CREATE INDEX idx_works_catalog_media_type
    ON works(is_catalog_only, media_type);

CREATE INDEX idx_works_collection_id
    ON works (collection_id);

CREATE INDEX idx_works_collection_ordinal_sort
    ON works(collection_id, ordinal_sort);

CREATE INDEX idx_works_curator_state
    ON works(curator_state) WHERE curator_state IS NOT NULL;

CREATE INDEX idx_works_media_type
    ON works (media_type);

CREATE INDEX idx_works_ownership_media_type
    ON works(ownership, media_type);

CREATE INDEX idx_works_parent_key
    ON works(media_type, parent_key) WHERE parent_key IS NOT NULL;

CREATE INDEX idx_works_parent_work_id ON works(parent_work_id);

CREATE INDEX idx_works_ready_at ON works (ready_at);

CREATE INDEX idx_works_wikidata_qid
                    ON works(wikidata_qid) WHERE wikidata_qid IS NOT NULL;

CREATE INDEX idx_works_work_kind      ON works(work_kind) WHERE work_kind != 'standalone';

CREATE INDEX ix_ai_cloud_batch ON ai_cloud_charges(batch) WHERE batch IS NOT NULL;

CREATE INDEX ix_ai_cloud_payer_time ON ai_cloud_charges(owner, started);

CREATE INDEX ix_ai_mood_attempts_service ON ai_mood_attempts(service_id,started);

CREATE INDEX ix_ai_usage_records_caller ON ai_usage_records(caller_kind, caller_id, started_at);

CREATE INDEX ix_ai_usage_records_started ON ai_usage_records(started_at);

CREATE INDEX ix_application_events_library_sequence ON application_events(library_id, sequence);

CREATE INDEX ix_application_events_occurred ON application_events(occurred_at);

CREATE INDEX ix_application_events_profile_sequence ON application_events(profile_id, sequence);

CREATE INDEX ix_application_events_type_sequence ON application_events(event_type, sequence);

CREATE INDEX ix_application_webhook_attempts_webhook_time
    ON application_webhook_attempts(webhook_id, attempted_at DESC);

CREATE INDEX ix_application_webhook_delivery_due ON application_webhook_deliveries(status,next_attempt_at);

CREATE INDEX ix_application_webhooks_application ON application_webhooks(application_id);

CREATE INDEX ix_approval_records_item ON approval_records(item_kind, item_id, approved_at);

CREATE INDEX ix_backup_copies_destination ON backup_copies (destination_id, created_at DESC);

CREATE INDEX ix_bookmarks_notebook ON audiobook_bookmarks(profile_id, created_at) WHERE is_global=0;

CREATE INDEX ix_collection_view_sources_collection
    ON collection_view_sources(collection_id, position, id);

CREATE INDEX ix_collection_view_sources_owner
    ON collection_view_sources(owner_profile_id, source_kind, collection_id, id);

CREATE INDEX ix_delivery_intervals_time ON delivery_intervals(end_ms);

CREATE INDEX ix_doc_field_values_field
    ON doc_field_values(field_id, item_id);

CREATE INDEX ix_doc_item_details_correspondent
    ON doc_item_details(correspondent_id, item_id);

CREATE INDEX ix_doc_item_details_state
    ON doc_item_details(filing_state, document_date);

CREATE INDEX ix_doc_item_details_type
    ON doc_item_details(doc_type_id, item_id);

CREATE INDEX ix_doc_rules_owner_order
    ON doc_rules(owner_profile_id, personal_space_id, sort_order, id);

CREATE INDEX ix_folder_first_checks_held ON folder_first_checks (state, library_id) WHERE state IN ('checking', 'paused');

CREATE INDEX ix_folder_first_checks_library ON folder_first_checks (library_id);

CREATE INDEX ix_health_batch ON library_health_changes(repair_id);

CREATE INDEX ix_highlights_notebook ON reader_highlights(user_id, created_at);

CREATE INDEX ix_item_extra_groups_folder ON item_extra_groups (item_folder);

CREATE INDEX ix_item_extra_tag_links_tag ON item_extra_tag_links (tag_id);

CREATE INDEX ix_item_extras_folder ON item_extras (item_folder);

CREATE INDEX ix_item_extras_group ON item_extras (group_id);

CREATE INDEX ix_local_file_sources_device
    ON local_file_sources(device_id, indexed_at DESC, id);

CREATE INDEX ix_local_file_sources_file
    ON local_file_sources(file_id, indexed_at DESC);

CREATE INDEX ix_local_file_sources_library
    ON local_file_sources(library_id, file_path COLLATE NOCASE);

CREATE INDEX ix_local_file_sources_missing ON local_file_sources (source_id, missing_since) WHERE missing_since IS NOT NULL;

CREATE INDEX ix_local_file_sources_source
    ON local_file_sources(source_id, indexed_at DESC, id);

CREATE INDEX ix_local_files_hash
    ON local_files(content_hash COLLATE NOCASE);

CREATE INDEX ix_local_item_annotations_item
    ON local_item_annotations(item_id, annotation_kind, created_at);

CREATE INDEX ix_local_item_annotations_lookup
    ON local_item_annotations(annotation_kind, annotation_value, item_id);

CREATE INDEX ix_local_item_annotations_people
    ON local_item_annotations(annotation_kind, reviewed_at, annotation_value, item_id)
    WHERE annotation_kind IN ('person_name', 'named_person', 'face_name',
                              'person_identity', 'face_identity');

CREATE INDEX ix_local_item_files_file
    ON local_item_files(file_id);

CREATE INDEX ix_local_item_files_item
    ON local_item_files(item_id, role, position);

CREATE INDEX ix_local_item_metadata_location
    ON local_item_metadata(location_name, latitude, longitude, item_id)
    WHERE latitude IS NOT NULL AND longitude IS NOT NULL;

CREATE INDEX ix_local_item_tag_links_tag
    ON local_item_tag_links(tag_id, item_id);

CREATE INDEX ix_local_items_active_discovery
    ON local_items(library_id, hidden, archived_at, trashed_at, id);

CREATE INDEX ix_local_items_added_by ON local_items (added_by_profile_id);

CREATE INDEX ix_local_items_keep_with ON local_items(photo_keep_with) WHERE photo_keep_with IS NOT NULL;

CREATE INDEX ix_local_items_library_atlas_timeline
    ON local_items(library_id, hidden, archived_at, trashed_at, media_kind,
                   favorite, COALESCE(captured_at, created_at), id);

CREATE INDEX ix_local_items_library_favorite_timeline
    ON local_items(library_id, favorite, archived_at, trashed_at,
                   COALESCE(captured_at, created_at) DESC, id DESC);

CREATE INDEX ix_local_items_library_kind
    ON local_items(library_id, media_kind, hidden, archived_at, trashed_at);

CREATE INDEX ix_local_items_library_timeline
    ON local_items(library_id, archived_at, trashed_at,
                   COALESCE(captured_at, created_at) DESC, id DESC);

CREATE INDEX ix_local_items_missing ON local_items (missing_since) WHERE missing_since IS NOT NULL;

CREATE INDEX ix_local_items_owner_timeline
    ON local_items(owner_profile_id, archived_at, trashed_at,
                   COALESCE(captured_at, created_at) DESC, id DESC);

CREATE INDEX ix_local_items_space_timeline
    ON local_items(personal_space_id, archived_at, trashed_at,
                   COALESCE(captured_at, created_at) DESC, id DESC);

CREATE INDEX ix_local_items_stack ON local_items(photo_stack_id, photo_stack_order) WHERE photo_stack_id IS NOT NULL;

CREATE INDEX ix_media_assets_path_folded ON media_assets (lower(replace(file_path_root, '\', '/')));

CREATE INDEX ix_media_editor_commits_asset ON media_editor_commits(asset_id, committed_at);

CREATE INDEX ix_media_file_write_intents_dispatch ON media_file_write_intents (status, lease_expires_at, updated_at);

CREATE INDEX ix_media_file_write_intents_move ON media_file_write_intents (move_step) WHERE move_step IS NOT NULL;

CREATE INDEX ix_media_inspection_holds_tool ON media_inspection_holds(tool_id, held_at);

CREATE INDEX ix_notifications_group ON notifications (group_key, updated_at);

CREATE INDEX ix_notifications_updated ON notifications (updated_at DESC);

CREATE INDEX ix_offline_progress_applied ON offline_progress(profile_id, asset_id, applied_revision) WHERE applied_revision IS NOT NULL;

CREATE INDEX ix_offline_progress_pending ON offline_progress(profile_id, asset_id) WHERE candidate IS NOT NULL;

CREATE INDEX ix_personal_status_history ON personal_status_commands(profile_id, target_id, changed_at);

CREATE INDEX ix_playback_telemetry_active ON playback_telemetry_sessions(last_observed_at DESC) WHERE ended_at IS NULL;

CREATE INDEX ix_playback_telemetry_device ON playback_telemetry_sessions(device_id,started_at DESC,id) WHERE device_id IS NOT NULL;

CREATE INDEX ix_playback_telemetry_history ON playback_telemetry_sessions(ended_at DESC,id);

CREATE INDEX ix_playback_telemetry_library ON playback_telemetry_sessions(library_id,started_at DESC,id);

CREATE INDEX ix_playback_telemetry_profile ON playback_telemetry_sessions(account_id,profile_id,started_at DESC,id);

CREATE INDEX ix_profile_admin_unlocks_profile ON profile_admin_unlocks(profile_id);

CREATE INDEX ix_profiles_household ON profiles(household_id);

CREATE INDEX ix_readest_item ON readest_receipts(profile_id,asset_id,item_id);

CREATE INDEX ix_reading_sync_audio ON reading_sync_pairs(audio_id);

CREATE INDEX ix_reading_sync_pending ON reading_sync_windows(priority, retry_at)
    WHERE result_json IS NULL;

CREATE INDEX ix_scheduled_task_runs_task_started ON scheduled_task_runs(task_key, started_at DESC);

CREATE INDEX ix_story_audio ON audiobook_bookmarks(profile_id, story_audio_id)
    WHERE story_audio_id IS NOT NULL;

CREATE INDEX ix_tv_episode_credits_show ON tv_episode_credits(show_work_id, season, episode);

CREATE INDEX ix_unmatched_assets_due ON unmatched_assets (next_retry_at) WHERE kept_as_is = 0;

CREATE INDEX ix_unmatched_assets_library ON unmatched_assets (library_id, kept_as_is, first_unmatched_at);

CREATE INDEX ix_vault_galleries_library   ON vault_galleries(library_id, sort_order, updated_at DESC, id);

CREATE INDEX ix_vault_gallery_items_item  ON vault_gallery_items(item_id, gallery_id);

CREATE INDEX ix_vault_image_items_folder  ON vault_image_items(folder_id, item_id);

CREATE INDEX ix_vault_image_items_library ON vault_image_items(library_id, item_id);

CREATE INDEX ix_vault_image_tags_tag      ON vault_image_tags(tag_id, item_id);

CREATE INDEX ix_vault_move_items_move ON vault_move_items(move_id, state);

CREATE INDEX ix_vault_moves_state ON vault_moves(state);

CREATE INDEX ix_vault_section_grants_profile ON vault_section_grants(profile_id);

CREATE INDEX ix_view_devices_space_backup
    ON view_devices(personal_space_id, last_backup_at DESC, id);

CREATE INDEX ix_view_duplicate_groups_state ON view_duplicate_groups(scope_kind, state);

CREATE INDEX ix_view_galleries_owner_order
    ON view_galleries(owner_profile_id, sort_order, updated_at DESC, id);

CREATE INDEX ix_view_galleries_space_kind
    ON view_galleries(personal_space_id, gallery_kind, updated_at DESC, id);

CREATE INDEX ix_view_gallery_items_gallery
    ON view_gallery_items(gallery_id, position, added_at, item_id);

CREATE INDEX ix_view_gallery_items_item
    ON view_gallery_items(item_id, gallery_id);

CREATE INDEX ix_view_gallery_shares_profile
    ON view_gallery_shares(profile_id, shared_at DESC, gallery_id);

CREATE INDEX ix_view_intake_files_state ON view_intake_files(state, content_kind);

CREATE INDEX ix_view_personal_spaces_library
    ON view_personal_spaces(library_id, owner_profile_id);

CREATE INDEX ix_view_sources_space_activity
    ON view_sources(personal_space_id, last_activity_at DESC, id);

CREATE INDEX ix_view_tidy_jobs_source ON view_tidy_jobs(source_id, state);

CREATE UNIQUE INDEX ux_accounts_normalized_sign_in_name
    ON accounts(normalized_sign_in_name);

CREATE UNIQUE INDEX ux_accounts_profile ON accounts(profile_id);

CREATE UNIQUE INDEX ux_collection_view_sources_gallery
    ON collection_view_sources(collection_id, gallery_id)
    WHERE source_kind = 'gallery';

CREATE UNIQUE INDEX ux_collections_custom_rule_hash
    ON collections(rule_hash)
    WHERE rule_hash IS NOT NULL AND is_enabled = 1 AND collection_type = 'Custom';

CREATE UNIQUE INDEX ux_doc_item_field_sources
    ON doc_item_field_sources(item_id, slot, COALESCE(field_id, zeroblob(16)));

CREATE UNIQUE INDEX ux_entity_assets_entity_type_source_url
    ON entity_assets(entity_id, asset_type, image_url COLLATE NOCASE)
    WHERE image_url IS NOT NULL AND length(trim(image_url)) > 0;

CREATE UNIQUE INDEX ux_entity_capability_states_key
ON entity_capability_states(entity_id, capability_id, COALESCE(sub_key, ''));

CREATE UNIQUE INDEX ux_file_hash_cache_path_nocase
    ON file_hash_cache(absolute_path COLLATE NOCASE);

CREATE UNIQUE INDEX ux_households_default ON households(is_default) WHERE is_default = 1;

CREATE UNIQUE INDEX ux_identity_jobs_entity_pass_active
    ON identity_jobs (entity_id, pass)
    WHERE state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview');

CREATE UNIQUE INDEX ux_local_item_single_primary
    ON local_item_files(item_id)
    WHERE role = 'primary';

CREATE UNIQUE INDEX ux_media_file_write_intents_asset ON media_file_write_intents (asset_id) WHERE asset_id IS NOT NULL;

CREATE UNIQUE INDEX ux_media_file_write_intents_local_item ON media_file_write_intents (local_item_id) WHERE local_item_id IS NOT NULL;

CREATE UNIQUE INDEX ux_media_operations_idempotency
ON media_operations(idempotency_key);

CREATE UNIQUE INDEX ux_playback_telemetry_active_player ON playback_telemetry_sessions(player_session_id) WHERE ended_at IS NULL;

CREATE UNIQUE INDEX ux_review_queue_pending_entity_trigger
    ON review_queue (entity_id, trigger)
    WHERE status = 'Pending';

CREATE UNIQUE INDEX ux_service_credentials_active_purpose
    ON service_credentials(purpose)
    WHERE revoked_at IS NULL;

CREATE UNIQUE INDEX ux_view_intake_files_open_path ON view_intake_files(current_path COLLATE NOCASE)
    WHERE state IN ('waiting', 'filing', 'rejected', 'stray');

CREATE UNIQUE INDEX ux_view_sources_personal_key ON view_sources(personal_space_id, source_key)
    WHERE scope_kind = 'personal' AND source_key IS NOT NULL;

CREATE UNIQUE INDEX ux_view_sources_shared_key ON view_sources(library_id, source_key)
    WHERE scope_kind = 'shared' AND source_key IS NOT NULL;

CREATE UNIQUE INDEX ux_works_child_parent_ordinal_sort
    ON works(parent_work_id, ordinal_sort)
    WHERE work_kind IN ('child', 'catalog')
      AND parent_work_id IS NOT NULL
      AND ordinal_sort IS NOT NULL
      AND (media_type != 'Audiobooks' OR parent_key IS NULL);

CREATE UNIQUE INDEX ux_works_nested_parent_ordinal
    ON works(media_type, parent_work_id, ordinal)
    WHERE work_kind = 'parent'
      AND parent_work_id IS NOT NULL
      AND ordinal IS NOT NULL;

CREATE UNIQUE INDEX ux_works_root_parent_key
    ON works(media_type, parent_key)
    WHERE work_kind = 'parent'
      AND parent_key IS NOT NULL
      AND parent_work_id IS NULL;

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

CREATE TRIGGER clear_changed_character AFTER UPDATE ON fictional_entities
WHEN (OLD.entity_sub_type='Character' OR NEW.entity_sub_type='Character') AND
    (OLD.label IS NOT NEW.label OR OLD.entity_sub_type IS NOT NEW.entity_sub_type OR
     OLD.fictional_universe_qid IS NOT NEW.fictional_universe_qid OR OLD.added_by_user IS NOT NEW.added_by_user) BEGIN
    DELETE FROM narration_evidence WHERE universe_qid IN (OLD.fictional_universe_qid, NEW.fictional_universe_qid);
END;

CREATE TRIGGER clear_new_character AFTER INSERT ON fictional_entities
WHEN NEW.entity_sub_type='Character' BEGIN
    DELETE FROM narration_evidence WHERE universe_qid = NEW.fictional_universe_qid;
END;

CREATE TRIGGER clear_removed_character AFTER DELETE ON fictional_entities
WHEN OLD.entity_sub_type='Character' BEGIN
    DELETE FROM narration_evidence WHERE universe_qid = OLD.fictional_universe_qid;
END;

CREATE TRIGGER clear_replaced_headings AFTER UPDATE OF content_hash, edition_id, status, is_orphaned ON media_assets
WHEN OLD.content_hash <> NEW.content_hash OR OLD.edition_id <> NEW.edition_id
     OR NEW.status <> 'Normal' OR NEW.is_orphaned <> 0
BEGIN
    DELETE FROM audiobook_headings WHERE audio_id = OLD.id;
END;

CREATE TRIGGER clear_replaced_narration AFTER UPDATE OF content_hash ON media_assets
WHEN OLD.content_hash <> NEW.content_hash BEGIN
    DELETE FROM narration_evidence WHERE asset_id = OLD.id;
END;

CREATE TRIGGER clear_unpaired_headings AFTER INSERT ON reading_sync_pairs
BEGIN
    DELETE FROM audiobook_headings WHERE audio_id = NEW.audio_id AND book_id IS NULL;
END;

CREATE TRIGGER lens_return AFTER UPDATE OF last_accessed,content_hash ON user_states
WHEN NEW.content_hash IS NOT OLD.content_hash OR
     julianday(NEW.last_accessed) - julianday(OLD.last_accessed) >= 1
BEGIN
    UPDATE user_states SET
        lens_previous_at = CASE WHEN NEW.content_hash=OLD.content_hash AND OLD.progress_pct>0
                                AND OLD.progress_pct<100 THEN OLD.last_accessed END,
        lens_returned_at = CASE WHEN NEW.content_hash=OLD.content_hash THEN NEW.last_accessed END
    WHERE user_id=NEW.user_id AND asset_id=NEW.asset_id;
END;

CREATE TRIGGER lens_track_insert AFTER INSERT ON subtitle_index_tracks WHEN NEW.state='Indexed'
BEGIN
    UPDATE subtitle_index_tracks SET lens_source_hash=(SELECT content_hash FROM media_assets WHERE id=NEW.asset_id)
    WHERE id=NEW.id;
END;

CREATE TRIGGER lens_track_update AFTER UPDATE OF indexed_at ON subtitle_index_tracks WHEN NEW.state='Indexed'
BEGIN
    UPDATE subtitle_index_tracks SET lens_source_hash=(SELECT content_hash FROM media_assets WHERE id=NEW.asset_id)
    WHERE id=NEW.id;
END;

CREATE TRIGGER notebook_bookmark_origin AFTER INSERT ON audiobook_bookmarks
WHEN NEW.notebook_hash IS NULL
BEGIN
    UPDATE audiobook_bookmarks SET notebook_hash=(SELECT content_hash FROM media_assets WHERE id=NEW.asset_id)
    WHERE id=NEW.id;
END;

CREATE TRIGGER notebook_highlight_origin AFTER INSERT ON reader_highlights
WHEN NEW.notebook_hash IS NULL
BEGIN
    UPDATE reader_highlights SET notebook_hash=(SELECT content_hash FROM media_assets WHERE id=NEW.asset_id)
    WHERE id=NEW.id;
END;

CREATE TRIGGER notebook_preserve_version BEFORE UPDATE OF content_hash ON media_assets
WHEN OLD.content_hash <> NEW.content_hash
BEGIN
    UPDATE reader_highlights SET notebook_hash=OLD.content_hash
    WHERE asset_id=OLD.id AND notebook_hash IS NULL;
    UPDATE audiobook_bookmarks SET notebook_hash=OLD.content_hash
    WHERE asset_id=OLD.id AND notebook_hash IS NULL;
END;

CREATE TRIGGER offline_asset_replaced AFTER UPDATE OF content_hash ON media_assets
WHEN OLD.content_hash IS NOT NEW.content_hash
BEGIN
    INSERT INTO offline_replaced_assets(asset_id) VALUES (NEW.id) ON CONFLICT DO NOTHING;
END;

CREATE TRIGGER readest_removed_annotation AFTER DELETE ON notebook_annotations
BEGIN
    UPDATE readest_receipts SET disposition='remove', version=version+1
    WHERE item_id=OLD.id AND asset_id=OLD.asset_id AND profile_id=OLD.profile_id AND disposition!='removed'
        AND device_id IN (SELECT id FROM client_devices WHERE client_version='readest-2');
END;

CREATE TRIGGER readest_removed_highlight AFTER DELETE ON reader_highlights
BEGIN
    UPDATE readest_receipts SET disposition='remove', version=version+1
    WHERE item_id=OLD.id AND asset_id=OLD.asset_id AND disposition!='removed'
        AND device_id IN (SELECT id FROM client_devices WHERE client_version='readest-2');
END;

CREATE TRIGGER reading_sync_invalidate AFTER UPDATE OF content_hash, edition_id, status, is_orphaned ON media_assets
WHEN OLD.content_hash <> NEW.content_hash OR OLD.edition_id <> NEW.edition_id
     OR NEW.status <> 'Normal' OR NEW.is_orphaned <> 0
BEGIN
    DELETE FROM reading_sync_pairs WHERE book_id = NEW.id OR audio_id = NEW.id;
END;

CREATE TRIGGER story_bookmark_deleted AFTER DELETE ON audiobook_bookmarks
BEGIN
    UPDATE audiobook_bookmarks SET story_audio_id = NULL WHERE story_audio_id = OLD.id;
END;

CREATE TRIGGER story_bookmark_moved AFTER UPDATE OF asset_id, position_seconds, profile_id, is_global, position_kind ON audiobook_bookmarks
WHEN NEW.asset_id <> OLD.asset_id OR NEW.position_seconds <> OLD.position_seconds OR NEW.profile_id <> OLD.profile_id
    OR NEW.is_global <> OLD.is_global OR NEW.position_kind <> OLD.position_kind
BEGIN
    UPDATE audiobook_bookmarks SET story_audio_id = NULL WHERE id = OLD.id OR story_audio_id = OLD.id;
END;

CREATE TRIGGER story_recording_replaced AFTER UPDATE OF content_hash, edition_id ON media_assets
WHEN NEW.content_hash IS NOT OLD.content_hash OR NEW.edition_id <> OLD.edition_id
BEGIN
    UPDATE audiobook_bookmarks SET story_audio_id = NULL WHERE story_audio_id IS NOT NULL
        AND (asset_id = NEW.id OR story_audio_id IN (SELECT id FROM audiobook_bookmarks WHERE asset_id = NEW.id));
END;

CREATE TRIGGER trg_application_events_no_vault
BEFORE INSERT ON application_events
WHEN (NEW.library_id IS NOT NULL
      AND EXISTS (SELECT 1 FROM vault_libraries WHERE UPPER(REPLACE(library_id, '-', '')) = HEX(NEW.library_id)))
  OR EXISTS (
      SELECT 1
      FROM media_assets ma
      JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE
      WHERE ma.id = UNHEX(REPLACE(NEW.subject_id, '-', ''))
         OR ma.edition_id IN (SELECT e.id FROM editions e WHERE e.work_id = UNHEX(REPLACE(NEW.subject_id, '-', ''))))
BEGIN SELECT RAISE(IGNORE); END;

CREATE TRIGGER trg_artwork_asset_context_search_delete
AFTER DELETE ON artwork_asset_context BEGIN
    DELETE FROM artwork_asset_search
    WHERE artwork_asset_id = old.artwork_asset_id AND search_text = old.search_text;
END;

CREATE TRIGGER trg_artwork_asset_context_search_insert
AFTER INSERT ON artwork_asset_context BEGIN
    INSERT INTO artwork_asset_search(artwork_asset_id, search_text)
    VALUES (new.artwork_asset_id, new.search_text);
END;

CREATE TRIGGER trg_artwork_asset_context_search_update
AFTER UPDATE OF search_text, artwork_asset_id ON artwork_asset_context BEGIN
    DELETE FROM artwork_asset_search
    WHERE artwork_asset_id = old.artwork_asset_id AND search_text = old.search_text;
    INSERT INTO artwork_asset_search(artwork_asset_id, search_text)
    VALUES (new.artwork_asset_id, new.search_text);
END;

CREATE TRIGGER trg_auth_sessions_nsfw_locked_on_profile_switch
AFTER UPDATE OF active_profile_id ON auth_sessions
WHEN OLD.active_profile_id <> NEW.active_profile_id
BEGIN DELETE FROM nsfw_session_unlocks WHERE session_id = NEW.id; END;

CREATE TRIGGER trg_local_item_tag_links_no_vault_image
BEFORE INSERT ON local_item_tag_links
WHEN EXISTS (SELECT 1 FROM vault_image_items WHERE item_id = NEW.item_id)
BEGIN SELECT RAISE(ABORT, 'A Vault image cannot use the shared tag list.'); END;

CREATE TRIGGER trg_local_items_content_kind_default AFTER INSERT ON local_items
WHEN NEW.content_kind IS NULL AND NEW.media_kind IN ('image', 'video', 'document')
BEGIN
    UPDATE local_items SET content_kind = CASE NEW.media_kind
            WHEN 'image' THEN 'photos' WHEN 'video' THEN 'personal_videos' ELSE 'documents' END
     WHERE id = NEW.id;
END;

CREATE TRIGGER trg_local_items_delete_search
BEFORE DELETE ON local_items
BEGIN
    DELETE FROM local_item_search
     WHERE rowid = (SELECT rowid FROM local_item_search_keys WHERE item_id = OLD.id);
END;

CREATE TRIGGER trg_local_items_scope_insert BEFORE INSERT ON local_items BEGIN
    SELECT CASE WHEN NEW.scope_kind='personal' AND NOT EXISTS (SELECT 1 FROM view_personal_spaces s WHERE s.id=NEW.personal_space_id AND s.library_id=NEW.library_id AND s.owner_profile_id=NEW.owner_profile_id) THEN RAISE(ABORT,'personal View item must match its owner and Personal Space library') WHEN NEW.scope_kind='shared' AND NOT EXISTS (SELECT 1 FROM view_shared_library s WHERE s.library_id=NEW.library_id) AND NOT EXISTS (SELECT 1 FROM vault_image_libraries v WHERE v.library_id=NEW.library_id) THEN RAISE(ABORT,'Shared View item must match the Shared library') END;
END;

CREATE TRIGGER trg_local_items_scope_update BEFORE UPDATE OF scope_kind,personal_space_id,owner_profile_id,library_id ON local_items BEGIN
    SELECT CASE WHEN NEW.scope_kind='personal' AND NOT EXISTS (SELECT 1 FROM view_personal_spaces s WHERE s.id=NEW.personal_space_id AND s.library_id=NEW.library_id AND s.owner_profile_id=NEW.owner_profile_id) THEN RAISE(ABORT,'personal View item must match its owner and Personal Space library') WHEN NEW.scope_kind='shared' AND NOT EXISTS (SELECT 1 FROM view_shared_library s WHERE s.library_id=NEW.library_id) AND NOT EXISTS (SELECT 1 FROM vault_image_libraries v WHERE v.library_id=NEW.library_id) THEN RAISE(ABORT,'Shared View item must match the Shared library') END;
END;

CREATE TRIGGER trg_local_items_vault_image_register
AFTER INSERT ON local_items
WHEN EXISTS (SELECT 1 FROM vault_image_libraries WHERE library_id = NEW.library_id)
BEGIN
    INSERT INTO vault_image_items (item_id, library_id, added_at) VALUES (NEW.id, NEW.library_id, NEW.created_at);
END;

CREATE TRIGGER trg_local_items_vault_library_fixed
BEFORE UPDATE OF library_id ON local_items
WHEN OLD.library_id IS NOT NEW.library_id
 AND (EXISTS (SELECT 1 FROM vault_image_libraries WHERE library_id = OLD.library_id)
   OR EXISTS (SELECT 1 FROM vault_image_libraries WHERE library_id = NEW.library_id))
BEGIN SELECT RAISE(ABORT, 'Items cannot be moved into or out of a Vault image library.'); END;

CREATE TRIGGER trg_media_assets_vault_library_fixed
BEFORE UPDATE OF library_id ON media_assets
WHEN OLD.library_id IS NOT NEW.library_id
 AND (EXISTS (SELECT 1 FROM vault_libraries WHERE library_id = OLD.library_id)
   OR EXISTS (SELECT 1 FROM vault_libraries WHERE library_id = NEW.library_id))
BEGIN SELECT RAISE(ABORT, 'Files cannot be moved into or out of a Vault library.'); END;

CREATE TRIGGER trg_personal_activity_no_vault
BEFORE INSERT ON personal_activity
WHEN NEW.asset_id IS NOT NULL
 AND EXISTS (
      SELECT 1
      FROM media_assets ma
      JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE
      WHERE ma.id = NEW.asset_id)
BEGIN SELECT RAISE(IGNORE); END;

CREATE TRIGGER trg_profile_credentials_vault_locked_on_change
AFTER UPDATE OF secret_hash ON profile_credentials
WHEN OLD.secret_hash <> NEW.secret_hash
BEGIN DELETE FROM nsfw_session_unlocks WHERE profile_id = NEW.profile_id AND method = 'pin'; END;

CREATE TRIGGER trg_profile_credentials_vault_locked_on_removal
AFTER DELETE ON profile_credentials
BEGIN DELETE FROM nsfw_session_unlocks WHERE profile_id = OLD.profile_id AND method = 'pin'; END;

CREATE TRIGGER trg_profile_nsfw_settings_eligible_insert
BEFORE INSERT ON profile_nsfw_settings
WHEN NEW.access_mode <> 'off'
 AND EXISTS (SELECT 1 FROM profiles WHERE id = NEW.profile_id AND role = 'RestrictedProfile')
BEGIN SELECT RAISE(ABORT, 'A Kids profile cannot have Vault access.'); END;

CREATE TRIGGER trg_profile_nsfw_settings_eligible_update
BEFORE UPDATE OF access_mode ON profile_nsfw_settings
WHEN NEW.access_mode <> 'off'
 AND EXISTS (SELECT 1 FROM profiles WHERE id = NEW.profile_id AND role = 'RestrictedProfile')
BEGIN SELECT RAISE(ABORT, 'A Kids profile cannot have Vault access.'); END;

CREATE TRIGGER trg_profile_nsfw_settings_mode_changed
AFTER UPDATE OF access_mode ON profile_nsfw_settings
WHEN OLD.access_mode <> NEW.access_mode
BEGIN DELETE FROM nsfw_session_unlocks WHERE profile_id = NEW.profile_id; END;

CREATE TRIGGER trg_profile_nsfw_settings_pin_needs_profile_pin_insert
BEFORE INSERT ON profile_nsfw_settings
WHEN NEW.access_mode = 'pin'
 AND NOT EXISTS (SELECT 1 FROM profile_credentials WHERE profile_id = NEW.profile_id AND credential_kind = 'ProfilePin')
BEGIN SELECT RAISE(ABORT, 'Set a PIN on this profile first.'); END;

CREATE TRIGGER trg_profile_nsfw_settings_pin_needs_profile_pin_update
BEFORE UPDATE OF access_mode ON profile_nsfw_settings
WHEN NEW.access_mode = 'pin'
 AND NOT EXISTS (SELECT 1 FROM profile_credentials WHERE profile_id = NEW.profile_id AND credential_kind = 'ProfilePin')
BEGIN SELECT RAISE(ABORT, 'Set a PIN on this profile first.'); END;

CREATE TRIGGER trg_profile_nsfw_settings_removed
AFTER DELETE ON profile_nsfw_settings
BEGIN DELETE FROM nsfw_session_unlocks WHERE profile_id = OLD.profile_id; END;

CREATE TRIGGER trg_profiles_nsfw_access_withdrawn
AFTER UPDATE OF role ON profiles
WHEN NEW.role = 'RestrictedProfile'
BEGIN
    UPDATE profile_nsfw_settings SET access_mode = 'off' WHERE profile_id = NEW.id AND access_mode <> 'off';
    DELETE FROM nsfw_session_unlocks WHERE profile_id = NEW.id;
END;

CREATE TRIGGER trg_profiles_vault_sections_withdrawn
AFTER UPDATE OF role ON profiles
WHEN NEW.role = 'RestrictedProfile'
BEGIN
    DELETE FROM vault_section_grants WHERE profile_id = NEW.id;
END;

CREATE TRIGGER trg_vault_activity_vault_only
BEFORE INSERT ON vault_activity
WHEN NOT EXISTS (
    SELECT 1 FROM media_assets ma JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE WHERE ma.id = NEW.asset_id)
BEGIN SELECT RAISE(ABORT, 'Only a Vault file can have Vault activity.'); END;

CREATE TRIGGER trg_vault_artwork_asset_removed
AFTER DELETE ON media_assets
BEGIN DELETE FROM vault_artwork WHERE owner_kind = 'asset' AND owner_id = OLD.id; END;

CREATE TRIGGER trg_vault_artwork_performer_removed
AFTER DELETE ON vault_performers
BEGIN DELETE FROM vault_artwork WHERE owner_kind = 'performer' AND owner_id = OLD.id; END;

CREATE TRIGGER trg_vault_artwork_studio_removed
AFTER DELETE ON vault_studios
BEGIN DELETE FROM vault_artwork WHERE owner_kind = 'studio' AND owner_id = OLD.id; END;

CREATE TRIGGER trg_vault_asset_performers_prune
AFTER DELETE ON vault_asset_performers
BEGIN DELETE FROM vault_performers WHERE id = OLD.performer_id AND NOT EXISTS (SELECT 1 FROM vault_asset_performers WHERE performer_id = OLD.performer_id); END;

CREATE TRIGGER trg_vault_asset_studios_prune
AFTER DELETE ON vault_asset_studios
BEGIN DELETE FROM vault_studios WHERE id = OLD.studio_id AND NOT EXISTS (SELECT 1 FROM vault_asset_studios WHERE studio_id = OLD.studio_id); END;

CREATE TRIGGER trg_vault_asset_tags_prune
AFTER DELETE ON vault_asset_tags
BEGIN DELETE FROM vault_tags WHERE id = OLD.tag_id AND NOT EXISTS (SELECT 1 FROM vault_asset_tags WHERE tag_id = OLD.tag_id); END;

CREATE TRIGGER trg_vault_field_sources_vault_only
BEFORE INSERT ON vault_field_sources
WHEN NOT EXISTS (
    SELECT 1 FROM media_assets ma JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE WHERE ma.id = NEW.asset_id)
BEGIN SELECT RAISE(ABORT, 'Only a Vault file can have Vault field sources.'); END;

CREATE TRIGGER trg_vault_file_fingerprints_vault_only
BEFORE INSERT ON vault_file_fingerprints
WHEN NOT EXISTS (
    SELECT 1 FROM media_assets ma JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE WHERE ma.id = NEW.asset_id)
BEGIN SELECT RAISE(ABORT, 'Only a Vault file can have Vault fingerprints.'); END;

CREATE TRIGGER trg_vault_galleries_cover_same_library
BEFORE UPDATE OF cover_item_id ON vault_galleries
WHEN NEW.cover_item_id IS NOT NULL
 AND NOT EXISTS (SELECT 1 FROM vault_image_items WHERE item_id = NEW.cover_item_id AND library_id = NEW.library_id)
BEGIN SELECT RAISE(ABORT, 'A gallery cover must be an image of its own Vault library.'); END;

CREATE TRIGGER trg_vault_galleries_cover_same_library_insert
BEFORE INSERT ON vault_galleries
WHEN NEW.cover_item_id IS NOT NULL
 AND NOT EXISTS (SELECT 1 FROM vault_image_items WHERE item_id = NEW.cover_item_id AND library_id = NEW.library_id)
BEGIN SELECT RAISE(ABORT, 'A gallery cover must be an image of its own Vault library.'); END;

CREATE TRIGGER trg_vault_gallery_items_same_library
BEFORE INSERT ON vault_gallery_items
WHEN (SELECT library_id FROM vault_image_items WHERE item_id = NEW.item_id)
     IS NOT (SELECT library_id FROM vault_galleries WHERE id = NEW.gallery_id)
BEGIN SELECT RAISE(ABORT, 'A gallery can only hold images of its own Vault library.'); END;

CREATE TRIGGER trg_vault_image_libraries_not_view
BEFORE INSERT ON vault_image_libraries
WHEN EXISTS (SELECT 1 FROM local_items WHERE library_id = NEW.library_id)
  OR EXISTS (SELECT 1 FROM view_personal_spaces WHERE library_id = NEW.library_id)
  OR EXISTS (SELECT 1 FROM view_shared_library WHERE library_id = NEW.library_id)
BEGIN SELECT RAISE(ABORT, 'A library that View already uses cannot hold Vault images.'); END;

CREATE TRIGGER trg_vault_image_tags_same_library
BEFORE INSERT ON vault_image_tags
WHEN lower((SELECT vil.vault_library_id FROM vault_image_items vii
              JOIN vault_image_libraries vil ON vil.library_id = vii.library_id
             WHERE vii.item_id = NEW.item_id))
     IS NOT lower((SELECT library_id FROM vault_tags WHERE id = NEW.tag_id))
BEGIN SELECT RAISE(ABORT, 'An image can only use the tags of its own Vault library.'); END;

CREATE TRIGGER trg_vault_libraries_images_in_use
BEFORE DELETE ON vault_libraries
WHEN EXISTS (SELECT 1 FROM vault_image_items vii
               JOIN vault_image_libraries vil ON vil.library_id = vii.library_id
              WHERE vil.vault_library_id = OLD.library_id)
BEGIN SELECT RAISE(ABORT, 'A Vault library that still has items cannot be removed.'); END;

CREATE TRIGGER trg_vault_libraries_in_use
BEFORE DELETE ON vault_libraries
WHEN EXISTS (SELECT 1 FROM media_assets WHERE library_id = OLD.library_id COLLATE NOCASE)
BEGIN SELECT RAISE(ABORT, 'A Vault library that still has items cannot be removed.'); END;

CREATE TRIGGER trg_vault_matches_vault_only
BEFORE INSERT ON vault_matches
WHEN NOT EXISTS (
    SELECT 1 FROM media_assets ma JOIN vault_libraries vl ON vl.library_id = ma.library_id COLLATE NOCASE WHERE ma.id = NEW.asset_id)
BEGIN SELECT RAISE(ABORT, 'Only a Vault file can have a Vault match.'); END;

CREATE TRIGGER trg_vault_section_grants_eligible
BEFORE INSERT ON vault_section_grants
WHEN EXISTS (SELECT 1 FROM profiles WHERE id = NEW.profile_id AND role = 'RestrictedProfile')
BEGIN SELECT RAISE(ABORT, 'A Kids profile cannot open a Vault section.'); END;

CREATE TRIGGER trg_view_galleries_cover_no_vault_image_insert
BEFORE INSERT ON view_galleries
WHEN NEW.cover_item_id IS NOT NULL AND EXISTS (SELECT 1 FROM vault_image_items WHERE item_id = NEW.cover_item_id)
BEGIN SELECT RAISE(ABORT, 'A Vault image cannot be a View gallery cover.'); END;

CREATE TRIGGER trg_view_galleries_cover_no_vault_image_update
BEFORE UPDATE OF cover_item_id ON view_galleries
WHEN NEW.cover_item_id IS NOT NULL AND EXISTS (SELECT 1 FROM vault_image_items WHERE item_id = NEW.cover_item_id)
BEGIN SELECT RAISE(ABORT, 'A Vault image cannot be a View gallery cover.'); END;

CREATE TRIGGER trg_view_gallery_items_no_vault_image
BEFORE INSERT ON view_gallery_items
WHEN EXISTS (SELECT 1 FROM vault_image_items WHERE item_id = NEW.item_id)
BEGIN SELECT RAISE(ABORT, 'A Vault image cannot be added to a View gallery.'); END;

CREATE TRIGGER trg_view_personal_space_identity_immutable
BEFORE UPDATE OF owner_profile_id,library_id ON view_personal_spaces
WHEN NEW.owner_profile_id<>OLD.owner_profile_id OR NEW.library_id<>OLD.library_id
BEGIN SELECT RAISE(ABORT,'Personal Space owner and library identities are immutable'); END;

CREATE TRIGGER trg_view_personal_space_shared_collision_insert
BEFORE INSERT ON view_personal_spaces WHEN EXISTS (
    SELECT 1 FROM view_shared_library WHERE library_id=NEW.library_id)
BEGIN SELECT RAISE(ABORT,'Personal Space library cannot use the Shared library identity'); END;

CREATE TRIGGER trg_view_personal_space_shared_collision_update
BEFORE UPDATE OF library_id ON view_personal_spaces WHEN EXISTS (
    SELECT 1 FROM view_shared_library WHERE library_id=NEW.library_id)
BEGIN SELECT RAISE(ABORT,'Personal Space library cannot use the Shared library identity'); END;

CREATE TRIGGER trg_view_personal_spaces_not_vault
BEFORE INSERT ON view_personal_spaces
WHEN EXISTS (SELECT 1 FROM vault_image_libraries WHERE library_id = NEW.library_id)
BEGIN SELECT RAISE(ABORT, 'A Vault image library cannot be a View library.'); END;

CREATE TRIGGER trg_view_shared_library_collision_insert
BEFORE INSERT ON view_shared_library WHEN EXISTS (
    SELECT 1 FROM view_personal_spaces WHERE library_id=NEW.library_id)
BEGIN SELECT RAISE(ABORT,'Shared library identity cannot be used by a Personal Space'); END;

CREATE TRIGGER trg_view_shared_library_delete
BEFORE DELETE ON view_shared_library
WHEN EXISTS (SELECT 1 FROM local_items WHERE scope_kind='shared' AND library_id=OLD.library_id)
BEGIN SELECT RAISE(ABORT,'Shared library identity cannot be deleted while it holds items'); END;

CREATE TRIGGER trg_view_shared_library_identity_immutable
BEFORE UPDATE OF library_id ON view_shared_library WHEN NEW.library_id<>OLD.library_id
BEGIN SELECT RAISE(ABORT,'Shared library identity is immutable'); END;

CREATE TRIGGER trg_view_shared_library_not_vault
BEFORE INSERT ON view_shared_library
WHEN EXISTS (SELECT 1 FROM vault_image_libraries WHERE library_id = NEW.library_id)
BEGIN SELECT RAISE(ABORT, 'A Vault image library cannot be a View library.'); END;

CREATE TRIGGER trg_view_sources_scope_insert BEFORE INSERT ON view_sources BEGIN
    SELECT CASE WHEN NEW.scope_kind='personal' AND NOT EXISTS (SELECT 1 FROM view_personal_spaces s WHERE s.id=NEW.personal_space_id AND s.library_id=NEW.library_id) THEN RAISE(ABORT,'personal View source must match its Personal Space library') WHEN NEW.scope_kind='shared' AND NOT EXISTS (SELECT 1 FROM view_shared_library s WHERE s.library_id=NEW.library_id) THEN RAISE(ABORT,'Shared View source must match the Shared library') END;
END;

CREATE TRIGGER trg_view_sources_scope_update BEFORE UPDATE OF scope_kind,personal_space_id,library_id ON view_sources BEGIN
    SELECT CASE WHEN NEW.scope_kind='personal' AND NOT EXISTS (SELECT 1 FROM view_personal_spaces s WHERE s.id=NEW.personal_space_id AND s.library_id=NEW.library_id) THEN RAISE(ABORT,'personal View source must match its Personal Space library') WHEN NEW.scope_kind='shared' AND NOT EXISTS (SELECT 1 FROM view_shared_library s WHERE s.library_id=NEW.library_id) THEN RAISE(ABORT,'Shared View source must match the Shared library') END;
END;

CREATE TRIGGER trg_works_series_lock_released_with_shelf
BEFORE DELETE ON collections
BEGIN UPDATE works SET series_placement_locked = 0 WHERE collection_id = OLD.id AND series_placement_locked = 1; END;

CREATE VIEW primary_person_media_credits AS
WITH asset_scope AS (
    SELECT ma.id AS media_asset_id,
           w.id AS work_id, w.media_type AS media_type,
           COALESCE(gp.id, p.id, w.id) AS root_work_id
    FROM media_assets ma
    INNER JOIN editions e ON e.id = ma.edition_id
    INNER JOIN works w ON w.id = e.work_id
    LEFT JOIN works p ON p.id = w.parent_work_id
    LEFT JOIN works gp ON gp.id = p.parent_work_id
),
array_candidates AS (
    SELECT scope.media_asset_id,
           cva.key AS credit_key,
           cva.ordinal AS billing_order,
           TRIM(cva.value) AS person_name,
           NULLIF(TRIM(cva.value_qid), '') AS person_qid,
           CASE
               WHEN cva.entity_id = scope.root_work_id THEN 0
               WHEN cva.entity_id = scope.work_id THEN 1
               ELSE 2
           END AS scope_priority
    FROM asset_scope scope
    INNER JOIN canonical_value_arrays cva
        ON cva.entity_id IN (scope.root_work_id, scope.work_id, scope.media_asset_id)
    WHERE cva.key IN (
              'author', 'narrator', 'director', 'artist', 'performer',
              'composer', 'illustrator', 'screenwriter', 'cast_member', 'voice_actor')
      AND NULLIF(TRIM(cva.value), '') IS NOT NULL
),
selected_arrays AS (
    SELECT candidate.media_asset_id,
           candidate.credit_key,
           candidate.billing_order,
           candidate.person_name,
           candidate.person_qid
    FROM array_candidates candidate
    WHERE candidate.scope_priority = (
        SELECT MIN(peer.scope_priority)
        FROM array_candidates peer
        WHERE peer.media_asset_id = candidate.media_asset_id
          AND peer.credit_key = candidate.credit_key
    )
),
claim_candidates AS (
    SELECT scope.media_asset_id,
           mc.claim_key AS credit_key,
           mc.rowid AS billing_order,
           TRIM(mc.claim_value) AS person_name,
           NULL AS person_qid,
           CASE
               WHEN mc.entity_id = scope.root_work_id THEN 0
               WHEN mc.entity_id = scope.work_id THEN 1
               ELSE 2
           END AS scope_priority
    FROM asset_scope scope
    INNER JOIN metadata_claims mc
        ON mc.entity_id IN (scope.root_work_id, scope.work_id, scope.media_asset_id)
    WHERE mc.is_current = 1 AND mc.claim_key IN (
              'author', 'narrator', 'director', 'artist', 'performer',
              'composer', 'illustrator', 'screenwriter', 'cast_member', 'voice_actor')
      AND NULLIF(TRIM(mc.claim_value), '') IS NOT NULL
      AND NOT EXISTS (
          SELECT 1
          FROM selected_arrays array_credit
          WHERE array_credit.media_asset_id = scope.media_asset_id
            AND array_credit.credit_key = mc.claim_key
      )
),
selected_claims AS (
    SELECT candidate.media_asset_id,
           candidate.credit_key,
           candidate.billing_order,
           candidate.person_name,
           candidate.person_qid
    FROM claim_candidates candidate
    WHERE candidate.scope_priority = (
        SELECT MIN(peer.scope_priority)
        FROM claim_candidates peer
        WHERE peer.media_asset_id = candidate.media_asset_id
          AND peer.credit_key = candidate.credit_key
    )
),
scalar_candidates AS (
    SELECT scope.media_asset_id,
           cv.key AS credit_key,
           0 AS billing_order,
           TRIM(cv.value) AS person_name,
           NULL AS person_qid,
           CASE
               WHEN cv.entity_id = scope.root_work_id THEN 0
               WHEN cv.entity_id = scope.work_id THEN 1
               ELSE 2
           END AS scope_priority
    FROM asset_scope scope
    INNER JOIN canonical_values cv
        ON cv.entity_id IN (scope.root_work_id, scope.work_id, scope.media_asset_id)
    WHERE cv.key IN (
              'author', 'narrator', 'director', 'artist', 'performer',
              'composer', 'illustrator', 'screenwriter', 'cast_member', 'voice_actor')
      AND NULLIF(TRIM(cv.value), '') IS NOT NULL
      AND NOT EXISTS (
          SELECT 1
          FROM selected_arrays array_credit
          WHERE array_credit.media_asset_id = scope.media_asset_id
            AND array_credit.credit_key = cv.key
      )
      AND NOT EXISTS (
          SELECT 1
          FROM selected_claims claim_credit
          WHERE claim_credit.media_asset_id = scope.media_asset_id
            AND claim_credit.credit_key = cv.key
      )
),
selected_scalars AS (
    SELECT candidate.media_asset_id,
           candidate.credit_key,
           candidate.billing_order,
           candidate.person_name,
           candidate.person_qid
    FROM scalar_candidates candidate
    WHERE candidate.scope_priority = (
        SELECT MIN(peer.scope_priority)
        FROM scalar_candidates peer
        WHERE peer.media_asset_id = candidate.media_asset_id
          AND peer.credit_key = candidate.credit_key
    )
),
selected_credits AS (
    SELECT * FROM selected_arrays
    UNION ALL
    SELECT * FROM selected_claims
    UNION ALL
    SELECT * FROM selected_scalars
)
SELECT DISTINCT credit.media_asset_id,
       person.id AS person_id,
       person.name AS person_name,
       person.wikidata_qid AS person_qid,
       credit.credit_key,
       credit.billing_order,
       CASE credit.credit_key
           WHEN 'author' THEN 'Author'
           WHEN 'narrator' THEN 'Narrator'
           WHEN 'director' THEN 'Director'
           WHEN 'artist' THEN 'Artist'
           WHEN 'performer' THEN 'Performer'
           WHEN 'composer' THEN 'Composer'
           WHEN 'illustrator' THEN 'Illustrator'
           WHEN 'screenwriter' THEN 'Screenwriter'
           WHEN 'cast_member' THEN 'Actor'
           WHEN 'voice_actor' THEN 'Voice Actor'
       END AS role
FROM selected_credits credit
INNER JOIN asset_scope item ON item.media_asset_id = credit.media_asset_id
    AND (item.media_type <> 'Music' OR credit.credit_key NOT IN ('author','narrator'))
INNER JOIN persons person
    ON (credit.person_qid IS NOT NULL
        AND person.wikidata_qid = credit.person_qid COLLATE NOCASE)
    OR (credit.person_qid IS NULL
        AND person.name = credit.person_name COLLATE NOCASE
        AND NOT EXISTS (
            SELECT 1 FROM persons other
            WHERE other.name = credit.person_name COLLATE NOCASE
              AND other.id != person.id
              AND (credit.credit_key != 'author' OR other.is_pseudonym >= person.is_pseudonym)
        ))
WHERE credit.credit_key != 'author'
   OR NOT EXISTS (
    SELECT 1
    FROM selected_credits collective_credit
    INNER JOIN persons collective_person
        ON (collective_credit.person_qid IS NOT NULL
            AND collective_person.wikidata_qid = collective_credit.person_qid COLLATE NOCASE)
        OR (collective_credit.person_qid IS NULL
            AND collective_person.name = collective_credit.person_name COLLATE NOCASE
        AND NOT EXISTS (
            SELECT 1 FROM persons other
            WHERE other.name = collective_credit.person_name COLLATE NOCASE
              AND other.id != collective_person.id
              AND (collective_credit.credit_key != 'author' OR other.is_pseudonym >= collective_person.is_pseudonym)
        ))
    WHERE collective_credit.media_asset_id = credit.media_asset_id
      AND collective_credit.credit_key = credit.credit_key
      AND collective_person.is_pseudonym = 1
      AND collective_person.id != person.id
);

CREATE VIEW work_owned_assets AS
SELECT e.work_id AS work_id, e.id AS edition_id, ma.id AS asset_id, 0 AS is_covered
FROM editions e
INNER JOIN media_assets ma ON ma.edition_id = e.id
UNION ALL
SELECT c.work_id, e.id, c.asset_id, 1
FROM media_asset_coverage c
INNER JOIN media_assets ma ON ma.id = c.asset_id
INNER JOIN editions e ON e.id = ma.edition_id
WHERE c.work_id <> e.work_id;

