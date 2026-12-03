-- Kept fixes (spec backup-and-restore D22, D23, WP8): two counters on the restore row, so the restore summary (WP11) can say how many fixes went back
-- in at identification (fixes_applied) and how many could not because their title no longer exists and the file went to Needs Review (fixes_to_review).
-- A fix whose file never came back unchanged is not counted here: it is the kept_fixes rows still waiting (their fingerprint matches no file).
ALTER TABLE backup_restores ADD COLUMN fixes_applied   INTEGER NOT NULL DEFAULT 0;
ALTER TABLE backup_restores ADD COLUMN fixes_to_review INTEGER NOT NULL DEFAULT 0;
