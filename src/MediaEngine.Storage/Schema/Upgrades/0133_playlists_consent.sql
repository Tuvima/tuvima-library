-- The built-in Application may request the separate consent. Existing device scopes stay untouched.
INSERT OR IGNORE INTO application_permission_grants(application_id,permission_id,granted_at)
SELECT id,'playlists.write',strftime('%Y-%m-%dT%H:%M:%fZ','now')
FROM applications WHERE id = X'00000000000000000000000000000004';
