CREATE TABLE profile_collection_guides (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    collection_id BLOB NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    source_work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    target_work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    note TEXT NOT NULL CHECK(length(note) BETWEEN 1 AND 500),
    enabled INTEGER NOT NULL CHECK(enabled IN (0, 1)),
    CHECK(source_work_id <> target_work_id),
    PRIMARY KEY(profile_id, collection_id, source_work_id, target_work_id)
);
