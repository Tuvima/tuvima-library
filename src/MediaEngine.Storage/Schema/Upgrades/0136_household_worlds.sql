-- Reviewed copies are independent of subsequent private changes.
CREATE TABLE household_worlds (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    source_hash TEXT NOT NULL,
    revision TEXT NOT NULL,
    facts TEXT NOT NULL,
    PRIMARY KEY(profile_id, asset_id)
);

-- Snapshot the reviewed placement only. Never copy a source note or a private label.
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
