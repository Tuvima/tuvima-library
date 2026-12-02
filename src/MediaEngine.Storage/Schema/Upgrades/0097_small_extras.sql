-- Small extras (spec small-extras): a message from an administrator to the household, per-person switches for theme music and
-- the weekly digest, and the weekly digests themselves.
--
-- household_messages holds a short message and who it is for. It is not kept longer than the retention in config/small-extras.json
-- (30 days): expires_at is set when it is sent and the Engine deletes expired rows. audience 'everyone' reaches every profile (Kids
-- included, including profiles made later); 'chosen' reaches only the profiles listed in household_message_recipients. A person
-- closing a message is one row in household_message_dismissals, so it never returns for them and never hides it from anyone else.
CREATE TABLE household_messages (
    id                  BLOB NOT NULL PRIMARY KEY,
    body                TEXT NOT NULL,
    audience            TEXT NOT NULL CHECK (audience IN ('everyone', 'chosen')),
    sent_by_profile_id  BLOB REFERENCES profiles(id) ON DELETE SET NULL,
    created_at          TEXT NOT NULL,       -- ISO 8601 UTC
    expires_at          TEXT NOT NULL        -- ISO 8601 UTC
);
CREATE INDEX idx_household_messages_expires ON household_messages(expires_at);

CREATE TABLE household_message_recipients (
    message_id  BLOB NOT NULL REFERENCES household_messages(id) ON DELETE CASCADE,
    profile_id  BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    PRIMARY KEY (message_id, profile_id)
);
CREATE INDEX idx_household_message_recipients_profile ON household_message_recipients(profile_id);

CREATE TABLE household_message_dismissals (
    message_id    BLOB NOT NULL REFERENCES household_messages(id) ON DELETE CASCADE,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    dismissed_at  TEXT NOT NULL,
    PRIMARY KEY (message_id, profile_id)
);

-- One row per person for the two small switches. A person with no row gets both off. digest_copy_to_profile_id is the parent
-- profile that also sees a Kids profile's weekly digest, chosen by an administrator of the household.
CREATE TABLE profile_extras_settings (
    profile_id                 BLOB    NOT NULL PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    theme_music_enabled        INTEGER NOT NULL DEFAULT 0 CHECK (theme_music_enabled IN (0, 1)),
    digest_enabled             INTEGER NOT NULL DEFAULT 0 CHECK (digest_enabled IN (0, 1)),
    digest_copy_to_profile_id  BLOB    REFERENCES profiles(id) ON DELETE SET NULL,
    digest_enabled_at          TEXT,              -- ISO 8601 UTC; when the digest was last switched on, so a new week is not built for a week before it was on
    updated_at                 TEXT    NOT NULL   -- ISO 8601 UTC
);

-- The weekly digest of one person: counts only, built from local data (personal_activity and the recent additions the person may
-- see). The unique pair (profile_id, week_start) is the durable job row: a week is built once per person, so a restart or a second
-- check never builds it twice. week_start is the local date (yyyy-MM-dd) of the Monday that begins the week the digest covers.
CREATE TABLE weekly_digests (
    id            BLOB NOT NULL PRIMARY KEY,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    week_start    TEXT NOT NULL,
    generated_at  TEXT NOT NULL,       -- ISO 8601 UTC
    payload_json  TEXT NOT NULL,
    UNIQUE (profile_id, week_start)
);

CREATE TABLE weekly_digest_dismissals (
    digest_id     BLOB NOT NULL REFERENCES weekly_digests(id) ON DELETE CASCADE,
    profile_id    BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    dismissed_at  TEXT NOT NULL,
    PRIMARY KEY (digest_id, profile_id)
);
