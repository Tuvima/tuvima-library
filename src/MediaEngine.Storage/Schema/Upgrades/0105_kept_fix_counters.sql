-- Kept fixes (spec backup-and-restore D22, D23, WP8).
--
-- Two counters on the restore row, so the restore summary (WP11) can say how many fixes went back in (fixes_applied) and how many could not
-- because what they name was still not in the Library after the file's hydration, so the file went to Needs Review (fixes_to_review). A fix whose
-- file never came back unchanged is not counted here: it is the kept_fixes rows still waiting (their fingerprint matches no file).
ALTER TABLE backup_restores ADD COLUMN fixes_applied   INTEGER NOT NULL DEFAULT 0;
ALTER TABLE backup_restores ADD COLUMN fixes_to_review INTEGER NOT NULL DEFAULT 0;

-- A fix whose Series, episode or title is not in the Library yet when the file is identified is not gone: the Library builds those during the
-- file's Wikidata hydration (possibly another file's). Such a fix is deferred (deferred_at is when) and tried again until no identity work is
-- left anywhere in the Library; settled_tries counts the tries made after that, so it is given up on (Needs Review) after a few tries and never
-- waits forever. last_tried_at is when it was last tried, so the retry visits the fix tried longest ago first and no fix is starved.
ALTER TABLE kept_fixes ADD COLUMN deferred_at   TEXT;
ALTER TABLE kept_fixes ADD COLUMN settled_tries INTEGER NOT NULL DEFAULT 0;
ALTER TABLE kept_fixes ADD COLUMN last_tried_at TEXT;
