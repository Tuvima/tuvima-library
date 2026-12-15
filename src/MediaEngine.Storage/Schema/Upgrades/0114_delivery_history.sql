-- Keep no names, artwork, titles, addresses or file paths here. Removing the
-- personal activity row also removes its diagnostic intervals.
CREATE TABLE delivery_history_policy (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    keep_days INTEGER NOT NULL CHECK (keep_days IN (0, 1, 7, 30)),
    collecting_since INTEGER NOT NULL
);
INSERT INTO delivery_history_policy VALUES (1, 30, 0);

CREATE TABLE delivery_intervals (
    session_id BLOB NOT NULL REFERENCES personal_activity(telemetry_session_id) ON DELETE CASCADE,
    end_ms INTEGER NOT NULL,
    start_ms INTEGER NOT NULL,
    is_start INTEGER NOT NULL,
    method TEXT NOT NULL,
    PRIMARY KEY(session_id, end_ms)
);
CREATE INDEX ix_delivery_intervals_time ON delivery_intervals(end_ms);
