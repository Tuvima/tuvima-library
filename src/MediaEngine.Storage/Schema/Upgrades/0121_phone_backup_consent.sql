-- A grant to the application only. Pairing must separately request and approve it.
INSERT OR IGNORE INTO application_permission_grants(application_id,permission_id,granted_at)
SELECT id,'view.upload',strftime('%Y-%m-%dT%H:%M:%fZ','now')
FROM applications WHERE id = X'00000000000000000000000000000004';

ALTER TABLE client_devices ADD COLUMN backup_revision INTEGER NOT NULL DEFAULT 0;
ALTER TABLE client_devices ADD COLUMN backup_confirmed INTEGER NOT NULL DEFAULT 0;
UPDATE client_devices SET backup_revision = 1 WHERE backup_profile_id IS NOT NULL;
ALTER TABLE client_devices ADD COLUMN backup_last_verified_at TEXT;
ALTER TABLE client_devices ADD COLUMN backup_started_at TEXT;
