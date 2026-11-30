-- The deferred enrichment list is gone (engine-and-dashboard-health-pass WP10): nothing has added to deferred_enrichment_queue since the earlier
-- redesign, and its reader (the Pass 2 batch, the recovery flush and the Run Pass 2 actions) was removed with it, so the table is empty on every
-- data store. Pre-release: nothing is carried across. Dropping a table drops its own indexes.
DROP TABLE deferred_enrichment_queue;
