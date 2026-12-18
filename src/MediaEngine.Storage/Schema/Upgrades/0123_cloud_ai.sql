-- A new machine must not inherit a key, a live grant or spend authority.
CREATE TABLE ai_cloud_payers (
    owner TEXT PRIMARY KEY NOT NULL,
    revision INTEGER NOT NULL DEFAULT 0,
    limits TEXT NOT NULL DEFAULT '{}',
    selected TEXT
);
CREATE TABLE ai_cloud_accounts (
    account TEXT PRIMARY KEY NOT NULL,
    owner TEXT NOT NULL,
    provider TEXT NOT NULL,
    generation INTEGER NOT NULL,
    encrypted TEXT NOT NULL,
    verified_until INTEGER NOT NULL DEFAULT 0,
    UNIQUE (owner,provider)
);
CREATE TABLE ai_cloud_charges (
    attempt TEXT PRIMARY KEY NOT NULL,
    owner TEXT NOT NULL,
    account TEXT NOT NULL,
    provider TEXT NOT NULL,
    model TEXT NOT NULL,
    tariff TEXT NOT NULL,
    task TEXT NOT NULL,
    started INTEGER NOT NULL,
    tokens INTEGER NOT NULL,
    micros INTEGER NOT NULL,
    ceiling INTEGER NOT NULL,
    status TEXT NOT NULL,
    summary TEXT,
    batch TEXT
);
CREATE INDEX ix_ai_cloud_payer_time ON ai_cloud_charges(owner, started);
CREATE INDEX ix_ai_cloud_batch ON ai_cloud_charges(batch) WHERE batch IS NOT NULL;
