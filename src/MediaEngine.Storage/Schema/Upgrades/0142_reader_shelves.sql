-- The shelf is an opt-in acquisition view. It never authorizes a file.
ALTER TABLE client_devices ADD COLUMN reader_next INTEGER NOT NULL DEFAULT 0 CHECK(reader_next IN (0,1));
ALTER TABLE client_devices ADD COLUMN reader_catalog_at TEXT;
ALTER TABLE client_devices ADD COLUMN reader_progress_at TEXT;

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
