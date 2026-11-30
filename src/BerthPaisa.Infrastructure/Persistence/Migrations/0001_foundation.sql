-- BerthPaisa schema v1: workspace foundation.
-- Conventions: ids are TEXT UUIDv7; money is INTEGER minor units + currency; dates are TEXT 'YYYY-MM-DD';
-- timestamps are TEXT ISO-8601 UTC; decimals (rates, quantities) are TEXT invariant-culture strings.

CREATE TABLE app_settings (
    key   TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

CREATE TABLE profiles (
    id          TEXT PRIMARY KEY,
    name        TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    kind        TEXT NOT NULL CHECK (kind IN ('self','partner','dependent','household','other')),
    color       TEXT NOT NULL DEFAULT '#0A84FF',
    is_primary  INTEGER NOT NULL DEFAULT 0 CHECK (is_primary IN (0,1)),
    sort_order  INTEGER NOT NULL DEFAULT 0,
    created_utc TEXT NOT NULL,
    archived_utc TEXT
);
CREATE UNIQUE INDEX ux_profiles_primary ON profiles(is_primary) WHERE is_primary = 1;

-- Encrypted (inside the database) history of important changes. Stores changed fields only.
CREATE TABLE audit_log (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    occurred_utc TEXT NOT NULL,
    profile_id   TEXT,
    entity_type  TEXT NOT NULL,
    entity_id    TEXT NOT NULL,
    action       TEXT NOT NULL CHECK (action IN ('create','update','delete','restore','import','rollback','apply')),
    summary      TEXT NOT NULL,
    before_json  TEXT,
    after_json   TEXT
);
CREATE INDEX ix_audit_entity ON audit_log(entity_type, entity_id);
CREATE INDEX ix_audit_time ON audit_log(occurred_utc);
