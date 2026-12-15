CREATE TABLE profile_document_tags (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    extra_id BLOB NOT NULL REFERENCES item_extras(id) ON DELETE CASCADE,
    name TEXT NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 64),
    name_key TEXT NOT NULL,
    PRIMARY KEY (profile_id, extra_id, name_key)
) WITHOUT ROWID;

CREATE INDEX idx_profile_document_tags_extra ON profile_document_tags(extra_id);
