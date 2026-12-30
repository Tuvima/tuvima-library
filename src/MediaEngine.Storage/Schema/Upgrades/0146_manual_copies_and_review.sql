-- A person's explicit copy log is independent of file progress and of any temporary Lens position.
CREATE TABLE manual_copy_progress (
    id BLOB PRIMARY KEY,
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    label TEXT NOT NULL,
    unit TEXT NOT NULL CHECK(unit IN ('Page','Chapter','Episode','Track','Minutes','Percent')),
    position INTEGER NOT NULL CHECK(position>=0),
    total INTEGER CHECK(total>0 AND total>=position),
    finished INTEGER NOT NULL CHECK(finished IN (0,1)),
    revision INTEGER NOT NULL,
    updated_at TEXT NOT NULL,
    UNIQUE(profile_id,work_id,label)
);

CREATE TABLE profile_review_options (
    profile_id BLOB PRIMARY KEY REFERENCES profiles(id) ON DELETE CASCADE,
    enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),
    day_goal INTEGER NOT NULL CHECK(day_goal BETWEEN 0 AND 366),
    title_goal INTEGER NOT NULL CHECK(title_goal BETWEEN 0 AND 100000)
);

-- Existing playback and reader activity supply digital days. Only collect manual days after opt-in.
CREATE TABLE manual_activity_days (
    profile_id BLOB NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    work_id BLOB NOT NULL REFERENCES works(id) ON DELETE CASCADE,
    day TEXT NOT NULL,
    finished INTEGER NOT NULL CHECK(finished IN (0,1)),
    PRIMARY KEY(profile_id,work_id,day)
);
