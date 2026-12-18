CREATE TABLE ai_routing (
    singleton INTEGER PRIMARY KEY CHECK (singleton=1),
    revision INTEGER NOT NULL DEFAULT 0,
    library_default TEXT NOT NULL DEFAULT 'none',
    mood_choice TEXT NOT NULL DEFAULT 'builtin',
    analysis_local INTEGER NOT NULL DEFAULT 1,
    route_revision INTEGER NOT NULL DEFAULT 0,
    since_utc TEXT NOT NULL DEFAULT '',
    cursor_id BLOB
);
INSERT INTO ai_routing(singleton) VALUES (1);

CREATE TABLE ai_services (
    id BLOB PRIMARY KEY NOT NULL,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE,
    origin TEXT NOT NULL,
    direct INTEGER NOT NULL DEFAULT 0,
    model TEXT NOT NULL
);

-- Excluded from backup. Even loopback must be verified again after restore.
CREATE TABLE ai_service_access (
    service_id BLOB PRIMARY KEY NOT NULL REFERENCES ai_services(id) ON DELETE CASCADE,
    protected_key TEXT,
    expires INTEGER NOT NULL
);

CREATE TABLE ai_mood_attempts (
    fingerprint TEXT PRIMARY KEY NOT NULL,
    service_id BLOB NOT NULL,
    started INTEGER NOT NULL,
    outcome TEXT NOT NULL,
    duration_ms INTEGER NOT NULL DEFAULT 0,
    source_claim BLOB NOT NULL,
    model TEXT NOT NULL
);
CREATE INDEX ix_ai_mood_attempts_service ON ai_mood_attempts(service_id,started);
