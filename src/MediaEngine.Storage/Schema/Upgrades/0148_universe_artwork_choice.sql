ALTER TABLE fictional_entity_user_overrides
    ADD COLUMN hide_provider_artwork INTEGER NOT NULL DEFAULT 0 CHECK (hide_provider_artwork IN (0, 1));
