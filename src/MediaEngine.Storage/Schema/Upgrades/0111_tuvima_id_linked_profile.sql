-- A Tuvima ID covers a household but stands for one person (contract 4.5, spec sign-in-without-email D3): record which profile is that person's,
-- the profile that did the one-time local sign-in. Only that profile gets administrator powers from a Tuvima ID sign-in. Pre-release: nothing is converted.
ALTER TABLE account_external_logins ADD COLUMN linked_profile_id BLOB REFERENCES profiles(id) ON DELETE SET NULL;
