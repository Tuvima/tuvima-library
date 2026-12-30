-- Keep compact receipts after resolution so delayed retries cannot reopen a choice.
-- Device revocation must not delete an unresolved reading position.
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

CREATE INDEX ix_offline_progress_pending ON offline_progress(profile_id, asset_id) WHERE candidate IS NOT NULL;
CREATE INDEX ix_offline_progress_applied ON offline_progress(profile_id, asset_id, applied_revision) WHERE applied_revision IS NOT NULL;

-- Legacy clients know only the asset id. A replacement makes that id alone
-- ambiguous permanently, even when a newer device has already saved progress.
CREATE TABLE offline_replaced_assets (
    asset_id BLOB NOT NULL PRIMARY KEY REFERENCES media_assets(id) ON DELETE CASCADE
);
-- Backfill only proven mismatches. An older Library need not have any history.
INSERT INTO offline_replaced_assets(asset_id)
SELECT DISTINCT a.id FROM media_assets a JOIN user_states s ON s.asset_id=a.id
WHERE length(s.content_hash)>0 AND s.content_hash<>a.content_hash;

CREATE TRIGGER offline_asset_replaced AFTER UPDATE OF content_hash ON media_assets
WHEN OLD.content_hash IS NOT NEW.content_hash
BEGIN
    INSERT INTO offline_replaced_assets(asset_id) VALUES (NEW.id) ON CONFLICT DO NOTHING;
END;
