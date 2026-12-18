-- The phone reports counts only. Only verified transfers can set backup_last_verified_at.
ALTER TABLE client_devices ADD COLUMN backup_queue_json TEXT;
