-- The Notebook owns all content. Track only per-delivery identity and synchronization fingerprints.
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
    version INTEGER NOT NULL DEFAULT 0,
    UNIQUE(device_id, profile_id, asset_id, full_hash, identity_key),
    UNIQUE(device_id, profile_id, asset_id, full_hash, item_id)
);
