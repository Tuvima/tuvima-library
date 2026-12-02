-- Tuvima ID link record (spec tuvima-id-sign-in, ID-WP1). At most one row (id is always 1). The row appears the first time an administrator starts
-- linking, holding only the random installation_id; the other columns are filled when Tuvima ID accepts the server and are emptied by removing the
-- row on unlink. hostname_label is the server's hidden Tuvima address (spec A12) and is never shown to anyone. plan_proof is the signed note from
-- Tuvima ID, kept as received and verified by the code that uses it. key_thumbprint says which public key is current, so a restore that brought back
-- this row without the private key (backups carry that only in the sealed keys bundle, spec A13) is noticed. The private key itself is never a column.
CREATE TABLE tuvima_id_link (
    id                    INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
    installation_id       TEXT    NOT NULL,
    server_id             TEXT,
    client_id             TEXT,
    server_name           TEXT,
    hostname_label        TEXT,
    plan_proof            TEXT,
    plan_proof_fetched_at TEXT,   -- ISO 8601 UTC
    key_thumbprint        TEXT,
    linked_at             TEXT,   -- ISO 8601 UTC
    created_at            TEXT    NOT NULL   -- ISO 8601 UTC
);
