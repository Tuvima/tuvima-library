-- Only a real delete queues a removal. A hidden, corrected or replaced entry is not a deletion.
ALTER TABLE readest_receipts ADD COLUMN disposition TEXT NOT NULL DEFAULT 'active'
    CHECK(disposition IN ('active','remove','removed','restore'));
ALTER TABLE readest_receipts ADD COLUMN review_json TEXT;

CREATE INDEX ix_readest_item ON readest_receipts(profile_id,asset_id,item_id);

CREATE TRIGGER readest_removed_highlight AFTER DELETE ON reader_highlights
BEGIN
    UPDATE readest_receipts SET disposition='remove', version=version+1
    WHERE item_id=OLD.id AND asset_id=OLD.asset_id AND disposition!='removed'
        AND device_id IN (SELECT id FROM client_devices WHERE client_version='readest-2');
END;

CREATE TRIGGER readest_removed_annotation AFTER DELETE ON notebook_annotations
BEGIN
    UPDATE readest_receipts SET disposition='remove', version=version+1
    WHERE item_id=OLD.id AND asset_id=OLD.asset_id AND profile_id=OLD.profile_id AND disposition!='removed'
        AND device_id IN (SELECT id FROM client_devices WHERE client_version='readest-2');
END;
