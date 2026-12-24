-- Personal receipts survive backups. Unapproved work and simulated spending do not.
ALTER TABLE private_world_changes ADD COLUMN draft_origin TEXT;
CREATE TABLE private_world_drafts (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    slot TEXT NOT NULL,
    version TEXT NOT NULL,
    state TEXT NOT NULL,
    expires INTEGER,
    PRIMARY KEY(profile_id,slot)
);
