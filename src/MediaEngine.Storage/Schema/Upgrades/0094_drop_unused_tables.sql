-- Four tables nothing has written to or read from are gone (engine-and-dashboard-health-pass WP6): alignment_jobs (book and audiobook
-- alignment queue), audio_fingerprints, pending_person_signals and resolver_cache. Their repositories were never asked for, so the tables
-- are empty on every data store. Pre-release: nothing is carried across. Dropping a table drops its own indexes.
DROP TABLE alignment_jobs;
DROP TABLE audio_fingerprints;
DROP TABLE pending_person_signals;
DROP TABLE resolver_cache;
