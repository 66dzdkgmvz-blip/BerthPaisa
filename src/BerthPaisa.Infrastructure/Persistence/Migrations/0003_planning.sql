-- BerthPaisa schema v3: budgets, schedules (bills/income/transfers), goals with versioned formulas, snapshots, dashboard layouts.

CREATE TABLE budgets (
    id           TEXT PRIMARY KEY,
    profile_id   TEXT NOT NULL REFERENCES profiles(id),
    name         TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    period       TEXT NOT NULL CHECK (period IN ('weekly','biweekly','monthly','quarterly','yearly')),
    start_date   TEXT NOT NULL,
    rollover     INTEGER NOT NULL DEFAULT 0,
    created_utc  TEXT NOT NULL,
    updated_utc  TEXT NOT NULL,
    archived_utc TEXT
);
CREATE INDEX ix_budgets_profile ON budgets(profile_id);

CREATE TABLE budget_lines (
    budget_id   TEXT NOT NULL REFERENCES budgets(id) ON DELETE CASCADE,
    category_id TEXT NOT NULL REFERENCES categories(id),
    limit_minor INTEGER NOT NULL CHECK (limit_minor >= 0),
    PRIMARY KEY (budget_id, category_id)
);

CREATE TABLE schedules (
    id                 TEXT PRIMARY KEY,
    profile_id         TEXT NOT NULL REFERENCES profiles(id),
    name               TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    kind               TEXT NOT NULL CHECK (kind IN ('bill','subscription','income','transfer','savings','debtpayment')),
    account_id         TEXT NOT NULL REFERENCES accounts(id),
    to_account_id      TEXT REFERENCES accounts(id),
    category_id        TEXT REFERENCES categories(id),
    amount_minor       INTEGER NOT NULL CHECK (amount_minor > 0),
    amount_is_estimate INTEGER NOT NULL DEFAULT 0,
    frequency          TEXT NOT NULL,
    anchor_date        TEXT NOT NULL,
    end_date           TEXT,
    interval           INTEGER NOT NULL DEFAULT 1,
    second_day         INTEGER,
    is_essential       INTEGER NOT NULL DEFAULT 0,
    is_active          INTEGER NOT NULL DEFAULT 1,
    payee              TEXT,
    match_window_days  INTEGER NOT NULL DEFAULT 4,
    notes              TEXT,
    created_utc        TEXT NOT NULL,
    updated_utc        TEXT NOT NULL
);
CREATE INDEX ix_schedules_profile ON schedules(profile_id);

-- The user's decision about a specific occurrence: paid (matched to a transaction) or skipped.
CREATE TABLE schedule_occurrences (
    schedule_id    TEXT NOT NULL REFERENCES schedules(id) ON DELETE CASCADE,
    due_date       TEXT NOT NULL,
    state          TEXT NOT NULL CHECK (state IN ('matched','skipped')),
    transaction_id TEXT REFERENCES transactions(id) ON DELETE SET NULL,
    resolved_utc   TEXT NOT NULL,
    PRIMARY KEY (schedule_id, due_date)
);

CREATE TABLE formulas (
    id              TEXT PRIMARY KEY,
    profile_id      TEXT NOT NULL REFERENCES profiles(id),
    name            TEXT NOT NULL,
    current_version INTEGER NOT NULL,
    created_utc     TEXT NOT NULL
);

-- Formula text is never edited in place: each change is a new version so past results stay reproducible.
CREATE TABLE formula_versions (
    formula_id  TEXT NOT NULL REFERENCES formulas(id) ON DELETE CASCADE,
    version     INTEGER NOT NULL,
    expression  TEXT NOT NULL CHECK (length(expression) <= 1000),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (formula_id, version)
);

CREATE TABLE goals (
    id                    TEXT PRIMARY KEY,
    profile_id            TEXT NOT NULL REFERENCES profiles(id),
    name                  TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    kind                  TEXT NOT NULL,
    fixed_target_minor    INTEGER,
    formula_id            TEXT REFERENCES formulas(id),
    target_date           TEXT,
    priority              INTEGER NOT NULL DEFAULT 1,
    planned_monthly_minor INTEGER NOT NULL DEFAULT 0,
    linked_account_id     TEXT REFERENCES accounts(id),
    manual_current_minor  INTEGER NOT NULL DEFAULT 0,
    annual_return         TEXT NOT NULL DEFAULT '0',
    status                TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','paused','completed','archived')),
    notes                 TEXT,
    created_utc           TEXT NOT NULL,
    updated_utc           TEXT NOT NULL
);
CREATE INDEX ix_goals_profile ON goals(profile_id);

CREATE TABLE goal_inputs (
    goal_id    TEXT NOT NULL REFERENCES goals(id) ON DELETE CASCADE,
    key        TEXT NOT NULL,
    label      TEXT NOT NULL,
    value      TEXT NOT NULL,
    unit       TEXT,
    sort_order INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (goal_id, key)
);

CREATE TABLE goal_dependencies (
    goal_id            TEXT NOT NULL REFERENCES goals(id) ON DELETE CASCADE,
    depends_on_goal_id TEXT NOT NULL REFERENCES goals(id) ON DELETE CASCADE,
    kind               TEXT NOT NULL DEFAULT 'startsafter',
    PRIMARY KEY (goal_id, depends_on_goal_id),
    CHECK (goal_id <> depends_on_goal_id)
);

CREATE TABLE goal_contributions (
    id           TEXT PRIMARY KEY,
    goal_id      TEXT NOT NULL REFERENCES goals(id) ON DELETE CASCADE,
    date         TEXT NOT NULL,
    amount_minor INTEGER NOT NULL,
    note         TEXT,
    created_utc  TEXT NOT NULL
);
CREATE INDEX ix_goal_contrib ON goal_contributions(goal_id);

-- Results of important calculations as they were, with the inputs and formula version used.
CREATE TABLE calculation_snapshots (
    id           TEXT PRIMARY KEY,
    profile_id   TEXT REFERENCES profiles(id),
    subject_type TEXT NOT NULL,
    subject_id   TEXT NOT NULL,
    calc_name    TEXT NOT NULL,
    calc_version TEXT NOT NULL,
    label        TEXT,
    inputs_json  TEXT NOT NULL,
    outputs_json TEXT NOT NULL,
    created_utc  TEXT NOT NULL
);
CREATE INDEX ix_snapshots_subject ON calculation_snapshots(subject_type, subject_id);

CREATE TABLE dashboard_layouts (
    id          TEXT PRIMARY KEY,
    scope_key   TEXT NOT NULL,
    name        TEXT NOT NULL,
    layout_json TEXT NOT NULL,
    is_active   INTEGER NOT NULL DEFAULT 0,
    created_utc TEXT NOT NULL,
    updated_utc TEXT NOT NULL
);
