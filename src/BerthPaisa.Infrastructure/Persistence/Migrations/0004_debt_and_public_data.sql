-- BerthPaisa schema v4: credit-card terms, statements, benefits; loan terms; public benchmark cache; user assumptions.

CREATE TABLE credit_cards (
    account_id              TEXT PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    issuer                  TEXT,
    network                 TEXT,
    purchase_apr            TEXT NOT NULL DEFAULT '0',
    cash_apr                TEXT,
    penalty_apr             TEXT,
    intro_apr               TEXT,
    intro_ends              TEXT,
    closing_day             INTEGER CHECK (closing_day IS NULL OR closing_day BETWEEN 1 AND 31),
    due_day                 INTEGER CHECK (due_day IS NULL OR due_day BETWEEN 1 AND 31),
    statement_balance_minor INTEGER,
    statement_date          TEXT,
    minimum_due_minor       INTEGER,
    min_floor_minor         INTEGER NOT NULL DEFAULT 2500,
    min_percent             TEXT NOT NULL DEFAULT '0.01',
    min_plus_interest       INTEGER NOT NULL DEFAULT 1,
    annual_fee_minor        INTEGER NOT NULL DEFAULT 0,
    annual_fee_month        INTEGER,
    reward_kind             TEXT NOT NULL DEFAULT 'none',
    base_reward_rate        TEXT NOT NULL DEFAULT '0',
    point_value_cents       TEXT NOT NULL DEFAULT '1',
    reward_rules_json       TEXT NOT NULL DEFAULT '[]',
    paid_in_full_last_cycle INTEGER NOT NULL DEFAULT 1,
    notes                   TEXT,
    updated_utc             TEXT NOT NULL
);

CREATE TABLE card_benefits (
    id                 TEXT PRIMARY KEY,
    account_id         TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    name               TEXT NOT NULL,
    annual_value_minor INTEGER NOT NULL DEFAULT 0,
    used_minor         INTEGER NOT NULL DEFAULT 0,
    is_estimate        INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE card_statements (
    id                      TEXT PRIMARY KEY,
    account_id              TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    closing_date            TEXT NOT NULL,
    due_date                TEXT NOT NULL,
    statement_balance_minor INTEGER NOT NULL,
    minimum_due_minor       INTEGER NOT NULL DEFAULT 0,
    interest_minor          INTEGER NOT NULL DEFAULT 0,
    fees_minor              INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX ix_card_statements ON card_statements(account_id, closing_date);

CREATE TABLE loans (
    account_id               TEXT PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    lender                   TEXT,
    original_principal_minor INTEGER NOT NULL,
    apr                      TEXT NOT NULL,
    term_months              INTEGER NOT NULL CHECK (term_months BETWEEN 1 AND 600),
    origination_date         TEXT NOT NULL,
    first_payment_date       TEXT NOT NULL,
    scheduled_payment_minor  INTEGER NOT NULL,
    escrow_minor             INTEGER NOT NULL DEFAULT 0,
    fees_minor               INTEGER NOT NULL DEFAULT 0,
    notes                    TEXT,
    updated_utc              TEXT NOT NULL
);

CREATE TABLE public_series (
    code             TEXT PRIMARY KEY,
    provider         TEXT NOT NULL,
    source_url       TEXT,
    retrieved_utc    TEXT,
    last_error       TEXT,
    last_error_utc   TEXT
);

CREATE TABLE public_observations (
    code  TEXT NOT NULL REFERENCES public_series(code) ON DELETE CASCADE,
    date  TEXT NOT NULL,
    value TEXT NOT NULL,
    PRIMARY KEY (code, date)
);

-- Manual assumptions are kept apart from published data and are never overwritten by a refresh.
CREATE TABLE user_assumptions (
    key         TEXT PRIMARY KEY,
    value       TEXT NOT NULL,
    note        TEXT,
    updated_utc TEXT NOT NULL
);
