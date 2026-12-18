-- Stacks are personal catalogue organization. No original is rewritten or moved.
ALTER TABLE local_items ADD COLUMN photo_stack_id BLOB;
ALTER TABLE local_items ADD COLUMN photo_stack_order INTEGER;
ALTER TABLE local_items ADD COLUMN photo_keep_with BLOB REFERENCES local_items(id) ON DELETE SET NULL;
CREATE INDEX ix_local_items_stack ON local_items(photo_stack_id, photo_stack_order) WHERE photo_stack_id IS NOT NULL;
CREATE INDEX ix_local_items_keep_with ON local_items(photo_keep_with) WHERE photo_keep_with IS NOT NULL;
