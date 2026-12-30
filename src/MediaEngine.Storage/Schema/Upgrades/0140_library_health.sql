-- A receipt belongs to one locked decision. Retire it only when that decision is undone.
CREATE TABLE library_health_changes (
    claim_id BLOB PRIMARY KEY NOT NULL REFERENCES metadata_claims(id) ON DELETE CASCADE,
    repair_id BLOB NOT NULL,
    before_json TEXT,
    applied_revision TEXT NOT NULL
);
CREATE INDEX ix_health_batch ON library_health_changes(repair_id);
