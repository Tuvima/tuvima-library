-- A KOReader partial checksum is a lookup hint, not an asset identity. Keep
-- old versions for the life of the pairing so ambiguous reuse fails closed.
CREATE TABLE reader_deliveries (
    device_id BLOB NOT NULL REFERENCES client_devices(id) ON DELETE CASCADE,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    document TEXT NOT NULL,
    asset_id BLOB NOT NULL,
    content_hash TEXT NOT NULL,
    full_hash TEXT NOT NULL,
    confirmed_revision INTEGER NOT NULL DEFAULT 0,
    last_point TEXT,
    pending_receipt BLOB,
    PRIMARY KEY(device_id, profile_id, document, asset_id, content_hash, full_hash)
);
