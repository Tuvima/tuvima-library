-- A resume heartbeat may arrive before the reader opens Lens. Keep the previous
-- activity boundary for this return only, without storing an activity log.
ALTER TABLE user_states ADD COLUMN lens_previous_at TEXT;
ALTER TABLE user_states ADD COLUMN lens_returned_at TEXT;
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

-- Earlier indexes have no source version. A line becomes usable for Lens
-- when its track is indexed against the current asset.
ALTER TABLE subtitle_index_tracks ADD COLUMN lens_source_hash TEXT;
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
