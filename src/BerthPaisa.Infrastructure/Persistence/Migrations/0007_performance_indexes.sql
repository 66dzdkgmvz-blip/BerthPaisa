-- BerthPaisa schema v7: covering indexes for large ledgers (measured against 50,000 transactions; see docs/TESTING.md).

-- Transaction list in its default order: read the first page straight from the index instead of sorting every row.
CREATE INDEX ix_tx_profile_date_created ON transactions(profile_id, date DESC, created_utc DESC) WHERE deleted_utc IS NULL;

-- Balances, list totals and per-account sums: answered from the index alone, without visiting table rows.
-- Ordered by account so per-account sums group in index order.
CREATE INDEX ix_tx_profile_account_cover ON transactions(profile_id, account_id, date, amount_minor, kind) WHERE deleted_utc IS NULL;

ANALYZE;
