-- BerthPaisa schema v5: securities, investment transactions, prices, watchlist; saved planning scenarios and their result history.

CREATE TABLE securities (
    id          TEXT PRIMARY KEY,
    symbol      TEXT CHECK (symbol IS NULL OR length(symbol) BETWEEN 1 AND 12),
    name        TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    asset_class TEXT NOT NULL,
    currency    TEXT NOT NULL DEFAULT 'USD',
    watch       INTEGER NOT NULL DEFAULT 0,
    created_utc TEXT NOT NULL
);
CREATE UNIQUE INDEX ux_securities_symbol ON securities(symbol) WHERE symbol IS NOT NULL;

CREATE TABLE investment_txns (
    id          TEXT PRIMARY KEY,
    account_id  TEXT NOT NULL REFERENCES accounts(id),
    security_id TEXT REFERENCES securities(id),
    date        TEXT NOT NULL,
    type        TEXT NOT NULL,
    quantity    TEXT NOT NULL DEFAULT '0',
    price       TEXT NOT NULL DEFAULT '0',
    amount_minor INTEGER NOT NULL DEFAULT 0,
    fees_minor  INTEGER NOT NULL DEFAULT 0,
    acquired_on TEXT,
    picks_json  TEXT,
    notes       TEXT,
    created_utc TEXT NOT NULL,
    deleted_utc TEXT
);
CREATE INDEX ix_invtx_account ON investment_txns(account_id, date) WHERE deleted_utc IS NULL;

-- Prices are public data or manual entries; the source and retrieval time are kept for provenance.
CREATE TABLE security_prices (
    security_id   TEXT NOT NULL REFERENCES securities(id) ON DELETE CASCADE,
    date          TEXT NOT NULL,
    price         TEXT NOT NULL,
    source        TEXT NOT NULL,
    retrieved_utc TEXT NOT NULL,
    PRIMARY KEY (security_id, date, source)
);

CREATE TABLE scenarios (
    id                    TEXT PRIMARY KEY,
    profile_id            TEXT NOT NULL REFERENCES profiles(id),
    name                  TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    description           TEXT,
    status                TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','archived')),
    start_json            TEXT NOT NULL,
    assumptions_json      TEXT NOT NULL,
    events_json           TEXT NOT NULL DEFAULT '[]',
    goal_adjustments_json TEXT NOT NULL DEFAULT '[]',
    created_utc           TEXT NOT NULL,
    updated_utc           TEXT NOT NULL
);
CREATE INDEX ix_scenarios_profile ON scenarios(profile_id);

-- Each saved run keeps the exact inputs and calculation version, so results can be reproduced later.
CREATE TABLE scenario_results (
    id           TEXT PRIMARY KEY,
    scenario_id  TEXT NOT NULL REFERENCES scenarios(id) ON DELETE CASCADE,
    calc_version TEXT NOT NULL,
    inputs_json  TEXT NOT NULL,
    summary_json TEXT NOT NULL,
    label        TEXT,
    created_utc  TEXT NOT NULL
);
CREATE INDEX ix_scenario_results ON scenario_results(scenario_id, created_utc);
