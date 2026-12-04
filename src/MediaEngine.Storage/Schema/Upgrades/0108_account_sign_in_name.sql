-- tuvima:foreign-keys-off
-- Sign in without email (spec sign-in-without-email, packet NE1). A sign-in is a name plus a password or passkey; email is no longer
-- anyone's identity. accounts.email and accounts.normalized_email are replaced by sign_in_name (shown) and normalized_sign_in_name
-- (compared, unique), both required.
--
-- Pre-release: nothing is converted. The storage epoch moves on, so a data store from before this step is reset instead of carried
-- forward, and StorageEpochGuard.CurrentEpoch is the same value. SQLite cannot rename or re-constrain a column in place, so accounts
-- is rebuilt; the runner has foreign keys off for this step (dropping the old table fires no foreign-key actions) and checks for
-- orphaned rows before committing. accounts has no triggers or views; its two indexes are recreated below. A row that somehow
-- exists keeps working under a name made from its id.
UPDATE storage_metadata SET value = 'guid-blob-v14-sign-in-name' WHERE key = 'storage_epoch';

CREATE TABLE accounts_new (
    id               BLOB NOT NULL PRIMARY KEY,
    sign_in_name     TEXT NOT NULL CHECK (length(trim(sign_in_name)) > 0),
    normalized_sign_in_name TEXT NOT NULL CHECK (length(trim(normalized_sign_in_name)) > 0),
    is_enabled       INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
    authorization_version INTEGER NOT NULL DEFAULT 1 CHECK (authorization_version > 0),
    created_at       TEXT NOT NULL,
    updated_at       TEXT NOT NULL,
    this_computer_only INTEGER NOT NULL DEFAULT 0 CHECK (this_computer_only IN (0, 1)),
    must_change_password INTEGER NOT NULL DEFAULT 0 CHECK (must_change_password IN (0, 1)),
    temporary_password_expires_at TEXT,
    profile_id       BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE
);

INSERT INTO accounts_new
    (id, sign_in_name, normalized_sign_in_name, is_enabled, authorization_version, created_at, updated_at,
     this_computer_only, must_change_password, temporary_password_expires_at, profile_id)
SELECT id, lower(hex(id)), upper(lower(hex(id))), is_enabled, authorization_version, created_at, updated_at,
       this_computer_only, must_change_password, temporary_password_expires_at, profile_id
  FROM accounts;

DROP TABLE accounts;
ALTER TABLE accounts_new RENAME TO accounts;

CREATE UNIQUE INDEX ux_accounts_normalized_sign_in_name
    ON accounts(normalized_sign_in_name);

CREATE UNIQUE INDEX ux_accounts_profile ON accounts(profile_id);
