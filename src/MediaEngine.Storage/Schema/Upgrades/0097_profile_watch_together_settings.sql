-- Watch Together settings (watch-together spec D7, section 5): the only thing the feature stores. One row per profile; a profile with no row gets the
-- defaults (invites allowed, a Kid's profile may not join). allow_invites lets other people invite this person to watch together. kids_may_join is the
-- parent's yes for a Kid's profile; it is read only for a Kid's profile. The session itself (title, position, who is in) lives in the Engine's memory and is never
-- written here. Deleting a profile removes its row.
CREATE TABLE profile_watch_together_settings (
    profile_id    BLOB    NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    allow_invites INTEGER NOT NULL DEFAULT 1 CHECK (allow_invites IN (0, 1)),
    kids_may_join INTEGER NOT NULL DEFAULT 0 CHECK (kids_may_join IN (0, 1)),
    updated_at    TEXT    NOT NULL   -- ISO 8601 UTC
);
