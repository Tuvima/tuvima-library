-- A curator can classify two encodings without changing, moving or deleting either file.
CREATE TABLE music_copy_reviews (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    first_asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    second_asset_id BLOB NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    recording_key TEXT NOT NULL,
    decision TEXT NOT NULL CHECK (decision IN ('keep', 'alternate', 'ignore')),
    CHECK (first_asset_id <> second_asset_id),
    PRIMARY KEY (profile_id, first_asset_id, second_asset_id)
);
CREATE INDEX idx_music_copy_reviews_second ON music_copy_reviews(second_asset_id);
CREATE INDEX idx_music_copy_reviews_first ON music_copy_reviews(first_asset_id);
