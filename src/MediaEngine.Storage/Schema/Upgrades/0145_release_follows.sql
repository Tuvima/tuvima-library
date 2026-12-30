-- These preferences belong to an individual Library profile. No external destinations.
CREATE TABLE profile_release_choices (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    category TEXT NOT NULL CHECK(category IN ('topic','wish','cadence')),
    subject TEXT NOT NULL,
    choice TEXT NOT NULL,
    PRIMARY KEY(profile_id,category,subject)
);

-- A change may be announced only while the viewer still has access. Never store its title,
-- artwork, a path or a private list of participants in an alert or the server notification inbox.
CREATE TABLE profile_release_status (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    item_key TEXT NOT NULL,
    release_date TEXT,
    previous_date TEXT,
    available INTEGER NOT NULL,
    released INTEGER NOT NULL,
    alert TEXT,
    changed_at TEXT,
    PRIMARY KEY(profile_id,item_key)
);
