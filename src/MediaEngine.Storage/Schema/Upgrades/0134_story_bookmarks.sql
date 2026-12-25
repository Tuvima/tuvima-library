-- Personal scene-to-narration placement. The EPUB side always comes from
-- the current reading sync map. Never copy text or times between editions.
ALTER TABLE audiobook_bookmarks ADD COLUMN story_audio_id BLOB;
CREATE INDEX ix_story_audio ON audiobook_bookmarks(profile_id, story_audio_id)
    WHERE story_audio_id IS NOT NULL;

CREATE TRIGGER story_bookmark_deleted AFTER DELETE ON audiobook_bookmarks
BEGIN
    UPDATE audiobook_bookmarks SET story_audio_id = NULL WHERE story_audio_id = OLD.id;
END;

CREATE TRIGGER story_bookmark_moved AFTER UPDATE OF asset_id, position_seconds, profile_id, is_global, position_kind ON audiobook_bookmarks
WHEN NEW.asset_id <> OLD.asset_id OR NEW.position_seconds <> OLD.position_seconds OR NEW.profile_id <> OLD.profile_id
    OR NEW.is_global <> OLD.is_global OR NEW.position_kind <> OLD.position_kind
BEGIN
    UPDATE audiobook_bookmarks SET story_audio_id = NULL WHERE id = OLD.id OR story_audio_id = OLD.id;
END;

CREATE TRIGGER story_recording_replaced AFTER UPDATE OF content_hash, edition_id ON media_assets
WHEN NEW.content_hash IS NOT OLD.content_hash OR NEW.edition_id <> OLD.edition_id
BEGIN
    UPDATE audiobook_bookmarks SET story_audio_id = NULL WHERE story_audio_id IS NOT NULL
        AND (asset_id = NEW.id OR story_audio_id IN (SELECT id FROM audiobook_bookmarks WHERE asset_id = NEW.id));
END;
