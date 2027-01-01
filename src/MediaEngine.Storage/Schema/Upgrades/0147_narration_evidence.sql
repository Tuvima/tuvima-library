-- Bounded local speech checkpoints. Never store audio, transcripts or profile progress.
CREATE TABLE narration_evidence (
    asset_id BLOB PRIMARY KEY NOT NULL REFERENCES media_assets(id) ON DELETE CASCADE,
    content_hash TEXT NOT NULL,
    work_qid TEXT NOT NULL,
    universe_qid TEXT NOT NULL,
    samples INTEGER NOT NULL,
    hits TEXT NOT NULL,
    retry_after INTEGER NOT NULL
);

CREATE TRIGGER clear_replaced_narration AFTER UPDATE OF content_hash ON media_assets
WHEN OLD.content_hash <> NEW.content_hash BEGIN
    DELETE FROM narration_evidence WHERE asset_id = OLD.id;
END;

-- A new alias can make an existing name ambiguous.
CREATE TRIGGER clear_new_character AFTER INSERT ON fictional_entities
WHEN NEW.entity_sub_type='Character' BEGIN
    DELETE FROM narration_evidence WHERE universe_qid = NEW.fictional_universe_qid;
END;

CREATE TRIGGER clear_changed_character AFTER UPDATE ON fictional_entities
WHEN (OLD.entity_sub_type='Character' OR NEW.entity_sub_type='Character') AND
    (OLD.label IS NOT NEW.label OR OLD.entity_sub_type IS NOT NEW.entity_sub_type OR
     OLD.fictional_universe_qid IS NOT NEW.fictional_universe_qid OR OLD.added_by_user IS NOT NEW.added_by_user) BEGIN
    DELETE FROM narration_evidence WHERE universe_qid IN (OLD.fictional_universe_qid, NEW.fictional_universe_qid);
END;

CREATE TRIGGER clear_removed_character AFTER DELETE ON fictional_entities
WHEN OLD.entity_sub_type='Character' BEGIN
    DELETE FROM narration_evidence WHERE universe_qid = OLD.fictional_universe_qid;
END;
