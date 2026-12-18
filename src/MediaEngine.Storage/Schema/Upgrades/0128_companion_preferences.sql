-- A transferred library must not carry personal consent or shared spending permissions.
CREATE TABLE ai_companion_preferences (
    profile_id BLOB PRIMARY KEY NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    revision INTEGER NOT NULL,
    choice TEXT NOT NULL DEFAULT 'off',
    confirm_cloud INTEGER NOT NULL DEFAULT 1,
    binding TEXT,
    funded INTEGER NOT NULL DEFAULT 0
);
