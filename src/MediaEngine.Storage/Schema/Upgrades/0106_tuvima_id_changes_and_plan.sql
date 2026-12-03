-- Tuvima ID changes feed, plan proof checks and lapse notices (spec tuvima-id-sign-in, ID-WP5). Two small tables.
--
-- tuvima_id_sync: at most one row (id is always 1), made the first time the server writes something it learned from Tuvima ID, and removed with
-- the link row (an unlink or a fresh link starts clean). changes_cursor is the opaque place in Tuvima ID's changes feed. suspended_reason is set
-- while Tuvima staff have suspended this server (text meant for the owner). plan_proof_keys is the last key list Tuvima ID published for plan proofs,
-- kept so the stored proof can be checked again offline after a restart; plan_checked_at is when a proof last passed every check;
-- plan_refresh_requested is set by a plan_changed change and cleared when a new proof passes; plan_proof_rejected_at is set when a fetched proof
-- failed a check (bad signature, wrong server, expired), which makes the plan read as unknown until a good proof arrives. latest_time_seen_at is the
-- latest moment this server has ever seen (the largest of the clock, a proof's issue time and the other times kept here); it only ever moves forward, so
-- setting the computer's clock back cannot revive an ended proof or undo a pause that the clock caused. All times ISO 8601 UTC.
--
-- tuvima_id_person_state: what Library knows about one person's Tuvima ID sign-in beyond the sign-in itself. It goes with the external login.
-- email_check_needed_at is set when Tuvima ID said the verified email changed, so the email link is not trusted until it is checked again.
-- lapse_notice_shown_at is set once the person has been told the plan is ending or paused and offered a local password.
CREATE TABLE tuvima_id_sync (
    id                         INTEGER NOT NULL PRIMARY KEY CHECK (id = 1) REFERENCES tuvima_id_link(id) ON DELETE CASCADE,
    changes_cursor             TEXT,
    changes_checked_at         TEXT,
    suspended_reason           TEXT,
    suspended_at               TEXT,
    plan_proof_keys            TEXT,
    plan_proof_keys_fetched_at TEXT,
    plan_checked_at            TEXT,
    plan_refresh_requested     INTEGER NOT NULL DEFAULT 0,
    plan_proof_rejected_at     TEXT,
    latest_time_seen_at        TEXT
);

CREATE TABLE tuvima_id_person_state (
    external_login_id     BLOB NOT NULL PRIMARY KEY REFERENCES account_external_logins(id) ON DELETE CASCADE,
    email_check_needed_at TEXT,
    lapse_notice_shown_at TEXT
);
