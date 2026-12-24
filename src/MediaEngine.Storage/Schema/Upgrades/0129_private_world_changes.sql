-- One accepted, personal assertion (or its compensating change) per receipt.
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
    reveal_pct INTEGER CHECK (reveal_pct BETWEEN 1 AND 100),
    PRIMARY KEY (profile_id, work_id, operation_id),
    UNIQUE (profile_id, work_id, revision),
    UNIQUE (profile_id, work_id, reverses),
    CHECK (reverses IS NOT NULL OR (character_id IS NOT NULL AND craft_id IS NOT NULL
        AND character_name IS NOT NULL AND craft_name IS NOT NULL AND craft_type IS NOT NULL
        AND crew_role IS NOT NULL AND citation IS NOT NULL))
);
