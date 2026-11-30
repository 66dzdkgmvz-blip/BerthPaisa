-- BerthPaisa schema v2: ledger (accounts, categories, transactions, splits, ownership, reimbursements, tags, search).

CREATE TABLE accounts (
    id                       TEXT PRIMARY KEY,
    profile_id               TEXT NOT NULL REFERENCES profiles(id),
    name                     TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    type                     TEXT NOT NULL,
    institution              TEXT,
    last4                    TEXT CHECK (last4 IS NULL OR last4 GLOB '[0-9][0-9][0-9][0-9]'),
    currency                 TEXT NOT NULL DEFAULT 'USD',
    opening_balance_minor    INTEGER NOT NULL DEFAULT 0,
    opening_date             TEXT NOT NULL,
    credit_limit_minor       INTEGER,
    include_in_net_worth     INTEGER NOT NULL DEFAULT 1,
    include_in_safe_to_spend INTEGER NOT NULL DEFAULT 1,
    sort_order               INTEGER NOT NULL DEFAULT 0,
    notes                    TEXT,
    created_utc              TEXT NOT NULL,
    updated_utc              TEXT NOT NULL,
    archived_utc             TEXT
);
CREATE INDEX ix_accounts_profile ON accounts(profile_id);

CREATE TABLE categories (
    id           TEXT PRIMARY KEY,
    profile_id   TEXT NOT NULL REFERENCES profiles(id),
    parent_id    TEXT REFERENCES categories(id),
    name         TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 60),
    kind         TEXT NOT NULL CHECK (kind IN ('expense','income')),
    is_essential INTEGER NOT NULL DEFAULT 0,
    color        TEXT,
    sort_order   INTEGER NOT NULL DEFAULT 0,
    created_utc  TEXT NOT NULL,
    archived_utc TEXT
);
CREATE UNIQUE INDEX ux_categories_name ON categories(profile_id, coalesce(parent_id, ''), name COLLATE NOCASE);

CREATE TABLE counterparties (
    id                TEXT PRIMARY KEY,
    profile_id        TEXT NOT NULL REFERENCES profiles(id),
    name              TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    linked_profile_id TEXT REFERENCES profiles(id),
    created_utc       TEXT NOT NULL,
    archived_utc      TEXT
);
CREATE UNIQUE INDEX ux_counterparties_name ON counterparties(profile_id, name COLLATE NOCASE);

CREATE TABLE transactions (
    id                    TEXT PRIMARY KEY,
    profile_id            TEXT NOT NULL REFERENCES profiles(id),
    account_id            TEXT NOT NULL REFERENCES accounts(id),
    date                  TEXT NOT NULL,
    amount_minor          INTEGER NOT NULL,
    currency              TEXT NOT NULL DEFAULT 'USD',
    payee                 TEXT,
    memo                  TEXT,
    kind                  TEXT NOT NULL CHECK (kind IN ('standard','transfer','reimbursement','adjustment')),
    status                TEXT NOT NULL DEFAULT 'cleared' CHECK (status IN ('cleared','pending')),
    transfer_group_id     TEXT,
    counterparty_id       TEXT REFERENCES counterparties(id),
    import_batch_id       TEXT,
    import_fingerprint    TEXT,
    original_amount_minor INTEGER,
    original_currency     TEXT,
    fx_rate               TEXT,
    fx_date               TEXT,
    created_utc           TEXT NOT NULL,
    updated_utc           TEXT NOT NULL,
    deleted_utc           TEXT
);
CREATE INDEX ix_tx_profile_date ON transactions(profile_id, date DESC) WHERE deleted_utc IS NULL;
CREATE INDEX ix_tx_account_date ON transactions(account_id, date) WHERE deleted_utc IS NULL;
CREATE INDEX ix_tx_transfer ON transactions(transfer_group_id) WHERE transfer_group_id IS NOT NULL;
CREATE INDEX ix_tx_import ON transactions(import_batch_id) WHERE import_batch_id IS NOT NULL;
CREATE INDEX ix_tx_fingerprint ON transactions(import_fingerprint) WHERE import_fingerprint IS NOT NULL;
CREATE INDEX ix_tx_payee ON transactions(payee COLLATE NOCASE);

CREATE TABLE splits (
    id                   TEXT PRIMARY KEY,
    transaction_id       TEXT NOT NULL REFERENCES transactions(id) ON DELETE CASCADE,
    category_id          TEXT REFERENCES categories(id),
    amount_minor         INTEGER NOT NULL,
    memo                 TEXT,
    owner                TEXT NOT NULL DEFAULT 'self' CHECK (owner IN ('self','other')),
    counterparty_id      TEXT REFERENCES counterparties(id),
    reimbursement_status TEXT NOT NULL DEFAULT 'none' CHECK (reimbursement_status IN ('none','expected','requested','settled','forgiven')),
    requested_on         TEXT,
    sort_order           INTEGER NOT NULL DEFAULT 0,
    CHECK (owner = 'self' OR counterparty_id IS NOT NULL)
);
CREATE INDEX ix_splits_tx ON splits(transaction_id);
CREATE INDEX ix_splits_category ON splits(category_id);
CREATE INDEX ix_splits_other ON splits(counterparty_id) WHERE owner = 'other';

CREATE TABLE reimbursement_allocations (
    id                   TEXT PRIMARY KEY,
    reimbursement_txn_id TEXT NOT NULL REFERENCES transactions(id) ON DELETE CASCADE,
    split_id             TEXT NOT NULL REFERENCES splits(id) ON DELETE CASCADE,
    amount_minor         INTEGER NOT NULL CHECK (amount_minor > 0)
);
CREATE INDEX ix_ralloc_split ON reimbursement_allocations(split_id);
CREATE INDEX ix_ralloc_txn ON reimbursement_allocations(reimbursement_txn_id);

CREATE TABLE tags (
    id         TEXT PRIMARY KEY,
    profile_id TEXT NOT NULL REFERENCES profiles(id),
    name       TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 40)
);
CREATE UNIQUE INDEX ux_tags_name ON tags(profile_id, name COLLATE NOCASE);

CREATE TABLE transaction_tags (
    transaction_id TEXT NOT NULL REFERENCES transactions(id) ON DELETE CASCADE,
    tag_id         TEXT NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
    PRIMARY KEY (transaction_id, tag_id)
);

-- Full-text search over payee and memo. Lives inside the encrypted database like every other table.
CREATE VIRTUAL TABLE transactions_fts USING fts5(payee, memo, content='transactions', content_rowid='rowid', tokenize='unicode61 remove_diacritics 2');
CREATE TRIGGER trg_tx_fts_ai AFTER INSERT ON transactions BEGIN
    INSERT INTO transactions_fts(rowid, payee, memo) VALUES (new.rowid, new.payee, new.memo);
END;
CREATE TRIGGER trg_tx_fts_ad AFTER DELETE ON transactions BEGIN
    INSERT INTO transactions_fts(transactions_fts, rowid, payee, memo) VALUES ('delete', old.rowid, old.payee, old.memo);
END;
CREATE TRIGGER trg_tx_fts_au AFTER UPDATE OF payee, memo ON transactions BEGIN
    INSERT INTO transactions_fts(transactions_fts, rowid, payee, memo) VALUES ('delete', old.rowid, old.payee, old.memo);
    INSERT INTO transactions_fts(rowid, payee, memo) VALUES (new.rowid, new.payee, new.memo);
END;
