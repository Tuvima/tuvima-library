CREATE TABLE collection_presentation (
    identity_key TEXT NOT NULL PRIMARY KEY,
    display_name TEXT,
    hidden INTEGER NOT NULL DEFAULT 0 CHECK (hidden IN (0, 1))
);

CREATE TABLE profile_home_exclusions (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    item_id BLOB NOT NULL,
    PRIMARY KEY (profile_id, item_id)
);
