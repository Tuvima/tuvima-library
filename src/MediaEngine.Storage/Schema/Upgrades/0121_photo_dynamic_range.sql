ALTER TABLE local_item_metadata ADD COLUMN dynamic_range TEXT CHECK (dynamic_range IN ('hdr', 'sdr'));
ALTER TABLE local_item_metadata ADD COLUMN range_encoding TEXT;
ALTER TABLE local_item_metadata ADD COLUMN gain_map_type TEXT;
ALTER TABLE local_item_metadata ADD COLUMN range_version INTEGER;
ALTER TABLE local_item_metadata ADD COLUMN scan_version INTEGER;
ALTER TABLE local_item_metadata ADD COLUMN scan_created_at TEXT;
