-- Conversion jobs get the same claim and lease as media_operations (engine-and-dashboard-health-pass WP2): claiming a job records which
-- Engine took it (lease_owner) and until when it may keep it (lease_expires_at). A running job whose lease ran out, or that was claimed by an
-- Engine that is no longer running, is put back in the queue (or failed once it has been tried too often) instead of staying "running" forever.
-- NULL on a running job means it was claimed before leases existed or by code that recorded none, and counts as abandoned.
ALTER TABLE encode_jobs ADD COLUMN lease_owner TEXT NULL;
ALTER TABLE encode_jobs ADD COLUMN lease_expires_at TEXT NULL;
