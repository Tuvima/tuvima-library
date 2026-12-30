-- Delivery preferences are device-specific and grant no permissions.
ALTER TABLE client_devices ADD COLUMN enriched_epub INTEGER NOT NULL DEFAULT 0 CHECK(enriched_epub IN (0,1));

-- Existing deliveries are byte-for-byte originals. Only the EPUB adapter proves
-- identity of the spine and text files for a different set of delivered bytes.
ALTER TABLE reader_deliveries ADD COLUMN source_full_hash TEXT;
ALTER TABLE reader_deliveries ADD COLUMN locator_mapping TEXT NOT NULL DEFAULT 'original'
    CHECK(locator_mapping IN ('original','epub-same-spine-v1'));
