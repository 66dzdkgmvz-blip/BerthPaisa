-- BerthPaisa schema v8: allow PDF card statements as an import source (the format CHECK is widened by rebuilding the table).

CREATE TABLE import_batches_v8 (
    id                 TEXT PRIMARY KEY,
    profile_id         TEXT NOT NULL REFERENCES profiles(id),
    account_id         TEXT NOT NULL REFERENCES accounts(id),
    file_name          TEXT NOT NULL CHECK (length(file_name) BETWEEN 1 AND 200),
    file_sha256        TEXT NOT NULL,
    format             TEXT NOT NULL CHECK (format IN ('csv','xlsx','pdf')),
    total_rows         INTEGER NOT NULL,
    imported_rows      INTEGER NOT NULL,
    skipped_duplicates INTEGER NOT NULL,
    skipped_errors     INTEGER NOT NULL,
    mapping_json       TEXT NOT NULL,
    created_utc        TEXT NOT NULL,
    rolled_back_utc    TEXT
);
INSERT INTO import_batches_v8 SELECT id, profile_id, account_id, file_name, file_sha256, format, total_rows, imported_rows, skipped_duplicates,
    skipped_errors, mapping_json, created_utc, rolled_back_utc FROM import_batches;
DROP TABLE import_batches;
ALTER TABLE import_batches_v8 RENAME TO import_batches;
CREATE INDEX ix_import_batches_profile ON import_batches(profile_id, created_utc);
