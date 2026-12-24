-- Existing receipts describe crew. Keep their original operation and evidence.
ALTER TABLE private_world_changes ADD COLUMN subject_type TEXT NOT NULL DEFAULT 'individual';
ALTER TABLE private_world_changes ADD COLUMN relation TEXT NOT NULL DEFAULT 'Crew';
ALTER TABLE private_world_changes ADD COLUMN illustration TEXT;
ALTER TABLE private_world_changes ADD COLUMN replaces_operation TEXT;
