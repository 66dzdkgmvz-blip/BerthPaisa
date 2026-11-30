-- BerthPaisa schema v6: spreadsheet import batches (history + rollback), encrypted document attachments,
-- tax tags on categories, and notification dismissal state.

CREATE TABLE import_batches (
    id                 TEXT PRIMARY KEY,
    profile_id         TEXT NOT NULL REFERENCES profiles(id),
    account_id         TEXT NOT NULL REFERENCES accounts(id),
    file_name          TEXT NOT NULL CHECK (length(file_name) BETWEEN 1 AND 200),
    file_sha256        TEXT NOT NULL,
    format             TEXT NOT NULL CHECK (format IN ('csv','xlsx')),
    total_rows         INTEGER NOT NULL,
    imported_rows      INTEGER NOT NULL,
    skipped_duplicates INTEGER NOT NULL,
    skipped_errors     INTEGER NOT NULL,
    mapping_json       TEXT NOT NULL,
    created_utc        TEXT NOT NULL,
    rolled_back_utc    TEXT
);
CREATE INDEX ix_import_batches_profile ON import_batches(profile_id, created_utc);

-- Attachment content lives outside the database as AES-256-GCM encrypted files named by id (attachments/<id>.bin).
-- The original file name is metadata only; it is never used as a path.
CREATE TABLE attachments (
    id             TEXT PRIMARY KEY,
    profile_id     TEXT NOT NULL REFERENCES profiles(id),
    transaction_id TEXT REFERENCES transactions(id),
    account_id     TEXT REFERENCES accounts(id),
    file_name      TEXT NOT NULL CHECK (length(file_name) BETWEEN 1 AND 200),
    extension      TEXT NOT NULL,
    size_bytes     INTEGER NOT NULL CHECK (size_bytes >= 0),
    sha256         TEXT NOT NULL,
    note           TEXT,
    tax_year       INTEGER CHECK (tax_year IS NULL OR tax_year BETWEEN 1900 AND 2200),
    created_utc    TEXT NOT NULL
);
CREATE INDEX ix_attachments_profile ON attachments(profile_id, created_utc);
CREATE INDEX ix_attachments_tx ON attachments(transaction_id) WHERE transaction_id IS NOT NULL;

-- Which tax-summary line a category's spending counts toward (NULL = not tax-related).
ALTER TABLE categories ADD COLUMN tax_tag TEXT;
UPDATE categories SET tax_tag = 'mortgage-interest' WHERE name = 'Mortgage interest' COLLATE NOCASE;
UPDATE categories SET tax_tag = 'property-tax' WHERE name = 'Property tax' COLLATE NOCASE;
UPDATE categories SET tax_tag = 'medical' WHERE name COLLATE NOCASE IN ('Medical', 'Pharmacy', 'Dental & vision', 'Health insurance');
UPDATE categories SET tax_tag = 'charity' WHERE name = 'Gifts & donations' COLLATE NOCASE;
UPDATE categories SET tax_tag = 'education' WHERE name COLLATE NOCASE IN ('Tuition', 'Books & supplies');
UPDATE categories SET tax_tag = 'childcare' WHERE name = 'Childcare' COLLATE NOCASE;
UPDATE categories SET tax_tag = 'tax-paid' WHERE name = 'Taxes' COLLATE NOCASE;

CREATE TABLE notification_state (
    key           TEXT PRIMARY KEY,
    dismissed_utc TEXT,
    snoozed_until TEXT
);
