// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Planning;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SqlitePlanningStore : IPlanningStore
{
    private readonly WorkspaceSession _s;

    public SqlitePlanningStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    // ======================= Budgets =======================

    private sealed class BudgetRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Period { get; set; } = "";
        public string StartDate { get; set; } = "";
        public long Rollover { get; set; }
        public string? ArchivedUtc { get; set; }
    }

    public Task<IReadOnlyList<Budget>> BudgetsAsync(ProfileScope scope, bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<Budget>>(c =>
        {
            var rows = c.Query<BudgetRow>("SELECT id, profile_id, name, period, start_date, rollover, archived_utc FROM budgets WHERE profile_id IN @ids" +
                                          (includeArchived ? "" : " AND archived_utc IS NULL") + " ORDER BY name", new { ids = Ids(scope.ProfileIds) }).ToList();
            var lines = c.Query<(string BudgetId, string CategoryId, long Limit)>("SELECT budget_id, category_id, limit_minor FROM budget_lines WHERE budget_id IN @b",
                new { b = rows.Select(r => r.Id).ToList() }).ToLookup(l => l.BudgetId);
            return rows.Select(r => new Budget(G(r.Id), G(r.ProfileId), r.Name, E<BudgetPeriod>(r.Period), D(r.StartDate), r.Rollover == 1,
                lines[r.Id].Select(l => new BudgetLine(G(l.CategoryId), M(l.Limit))).ToList(), r.ArchivedUtc is not null)).ToList();
        });

    public Task SaveBudgetAsync(Budget b) =>
        _s.TransactAsync((c, tx) =>
        {
            var now = Now();
            c.Execute("""
                INSERT INTO budgets(id, profile_id, name, period, start_date, rollover, created_utc, updated_utc) VALUES (@id, @pid, @name, @period, @start, @roll, @now, @now)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, period = excluded.period, start_date = excluded.start_date, rollover = excluded.rollover, updated_utc = excluded.updated_utc
                """, new { id = G(b.Id), pid = G(b.ProfileId), name = b.Name.Trim(), period = E(b.Period), start = D(b.StartDate), roll = b.Rollover ? 1 : 0, now }, tx);
            c.Execute("DELETE FROM budget_lines WHERE budget_id = @id", new { id = G(b.Id) }, tx);
            foreach (var l in b.Lines)
                c.Execute("INSERT INTO budget_lines(budget_id, category_id, limit_minor) VALUES (@b, @c, @l)", new { b = G(b.Id), c = G(l.CategoryId), l = M(l.Limit) }, tx);
            SqliteLedgerStore.Audit(c, tx, b.ProfileId, "budget", b.Id.ToString(), "update", "Budget saved");
            return true;
        });

    public Task ArchiveBudgetAsync(Guid id) =>
        _s.RunAsync(c => c.Execute("UPDATE budgets SET archived_utc = @now WHERE id = @id", new { id = G(id), now = Now() }));

    // ======================= Schedules =======================

    private sealed class ScheduleRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string? ToAccountId { get; set; }
        public string? CategoryId { get; set; }
        public long AmountMinor { get; set; }
        public long AmountIsEstimate { get; set; }
        public string Frequency { get; set; } = "";
        public string AnchorDate { get; set; } = "";
        public string? EndDate { get; set; }
        public long Interval { get; set; }
        public long? SecondDay { get; set; }
        public long IsEssential { get; set; }
        public long IsActive { get; set; }
        public string? Payee { get; set; }
        public long MatchWindowDays { get; set; }

        public Schedule ToDomain() => new(G(Id), G(ProfileId), Name, E<ScheduleKind>(Kind), G(AccountId), GN(ToAccountId), GN(CategoryId), M(AmountMinor),
            AmountIsEstimate == 1, new RecurrenceRule(E<Frequency>(Frequency), D(AnchorDate), DN(EndDate), (int)Interval, (int?)SecondDay),
            IsEssential == 1, IsActive == 1, Payee, (int)MatchWindowDays);
    }

    public Task<IReadOnlyList<Schedule>> SchedulesAsync(ProfileScope scope, bool includeInactive = false) =>
        _s.RunAsync<IReadOnlyList<Schedule>>(c => c.Query<ScheduleRow>(
                "SELECT * FROM schedules WHERE profile_id IN @ids" + (includeInactive ? "" : " AND is_active = 1") + " ORDER BY name", new { ids = Ids(scope.ProfileIds) })
            .Select(r => r.ToDomain()).ToList());

    public Task SaveScheduleAsync(Schedule s, string? notes = null) =>
        _s.TransactAsync((c, tx) =>
        {
            // Both accounts must belong to the schedule's profile.
            var owners = c.Query<string>("SELECT profile_id FROM accounts WHERE id IN @ids", new { ids = new[] { G(s.AccountId), GN(s.ToAccountId) }.Where(x => x is not null).ToList() }, tx).Distinct().ToList();
            if (owners.Count != 1 || owners[0] != G(s.ProfileId)) throw new ValidationException(["Scheduled items can only use accounts from the same profile."]);
            var now = Now();
            c.Execute("""
                INSERT INTO schedules(id, profile_id, name, kind, account_id, to_account_id, category_id, amount_minor, amount_is_estimate, frequency, anchor_date, end_date,
                                      interval, second_day, is_essential, is_active, payee, match_window_days, notes, created_utc, updated_utc)
                VALUES (@id, @pid, @name, @kind, @acc, @to, @cat, @amt, @est, @freq, @anchor, @end, @interval, @second, @ess, @active, @payee, @window, @notes, @now, @now)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, kind = excluded.kind, account_id = excluded.account_id, to_account_id = excluded.to_account_id,
                  category_id = excluded.category_id, amount_minor = excluded.amount_minor, amount_is_estimate = excluded.amount_is_estimate, frequency = excluded.frequency,
                  anchor_date = excluded.anchor_date, end_date = excluded.end_date, interval = excluded.interval, second_day = excluded.second_day,
                  is_essential = excluded.is_essential, is_active = excluded.is_active, payee = excluded.payee, match_window_days = excluded.match_window_days,
                  notes = excluded.notes, updated_utc = excluded.updated_utc
                """, new
            {
                id = G(s.Id), pid = G(s.ProfileId), name = s.Name.Trim(), kind = E(s.Kind), acc = G(s.AccountId), to = GN(s.ToAccountId), cat = GN(s.CategoryId),
                amt = M(s.Amount), est = s.AmountIsEstimate ? 1 : 0, freq = E(s.Rule.Frequency), anchor = D(s.Rule.Anchor), end = DN(s.Rule.End),
                interval = s.Rule.Interval, second = s.Rule.SecondDay, ess = s.IsEssential ? 1 : 0, active = s.IsActive ? 1 : 0, payee = s.Payee,
                window = s.MatchWindowDays, notes, now,
            }, tx);
            SqliteLedgerStore.Audit(c, tx, s.ProfileId, "schedule", s.Id.ToString(), "update", "Scheduled item saved");
            return true;
        });

    public Task DeleteScheduleAsync(Guid id) =>
        _s.TransactAsync((c, tx) =>
        {
            var pid = c.QueryFirstOrDefault<string>("SELECT profile_id FROM schedules WHERE id = @id", new { id = G(id) }, tx);
            c.Execute("DELETE FROM schedules WHERE id = @id", new { id = G(id) }, tx);
            SqliteLedgerStore.Audit(c, tx, GN(pid), "schedule", id.ToString(), "delete", "Scheduled item deleted (past transactions are unaffected)");
            return true;
        });

    public Task<IReadOnlyList<OccurrenceResolution>> ResolutionsAsync(ProfileScope scope, DateOnly from, DateOnly to) =>
        _s.RunAsync<IReadOnlyList<OccurrenceResolution>>(c => c.Query<(string ScheduleId, string DueDate, string State, string? TransactionId)>("""
                SELECT o.schedule_id, o.due_date, o.state, o.transaction_id FROM schedule_occurrences o JOIN schedules s ON s.id = o.schedule_id
                WHERE s.profile_id IN @ids AND o.due_date >= @from AND o.due_date <= @to
                """, new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to) })
            .Select(r => new OccurrenceResolution(G(r.ScheduleId), D(r.DueDate), E<OccurrenceState>(r.State), GN(r.TransactionId))).ToList());

    public Task SetResolutionAsync(OccurrenceResolution r) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO schedule_occurrences(schedule_id, due_date, state, transaction_id, resolved_utc) VALUES (@s, @d, @st, @t, @now)
            ON CONFLICT(schedule_id, due_date) DO UPDATE SET state = excluded.state, transaction_id = excluded.transaction_id, resolved_utc = excluded.resolved_utc
            """, new { s = G(r.ScheduleId), d = D(r.DueDate), st = E(r.State), t = GN(r.TransactionId), now = Now() }));

    public Task ClearResolutionAsync(Guid scheduleId, DateOnly dueDate) =>
        _s.RunAsync(c => c.Execute("DELETE FROM schedule_occurrences WHERE schedule_id = @s AND due_date = @d", new { s = G(scheduleId), d = D(dueDate) }));

    public Task<IReadOnlyList<ActualForMatching>> ActualsAsync(ProfileScope scope, DateOnly from, DateOnly to) =>
        _s.RunAsync<IReadOnlyList<ActualForMatching>>(c => c.Query<(string Id, string AccountId, string Date, long Amount, string? Payee, string Kind)>("""
                SELECT id, account_id, date, amount_minor, payee, kind FROM transactions
                WHERE deleted_utc IS NULL AND profile_id IN @ids AND date >= @from AND date <= @to
                  AND id NOT IN (SELECT transaction_id FROM schedule_occurrences WHERE transaction_id IS NOT NULL)
                """, new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to) })
            .Select(r => new ActualForMatching(G(r.Id), G(r.AccountId), D(r.Date), M(r.Amount), r.Payee, E<TransactionKind>(r.Kind))).ToList());

    // ======================= Goals =======================

    private sealed class GoalRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public long? FixedTargetMinor { get; set; }
        public string? FormulaId { get; set; }
        public string? Expression { get; set; }
        public long? Version { get; set; }
        public string? TargetDate { get; set; }
        public long Priority { get; set; }
        public long PlannedMonthlyMinor { get; set; }
        public string? LinkedAccountId { get; set; }
        public long ManualCurrentMinor { get; set; }
        public string AnnualReturn { get; set; } = "0";
        public string Status { get; set; } = "";
        public string? Notes { get; set; }
    }

    public Task<IReadOnlyList<Goal>> GoalsAsync(ProfileScope scope, bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<Goal>>(c =>
        {
            var rows = c.Query<GoalRow>("""
                SELECT g.*, fv.expression, fv.version FROM goals g
                LEFT JOIN formulas f ON f.id = g.formula_id
                LEFT JOIN formula_versions fv ON fv.formula_id = f.id AND fv.version = f.current_version
                WHERE g.profile_id IN @ids
                """ + (includeArchived ? "" : " AND g.status <> 'archived'") + " ORDER BY g.priority, g.name", new { ids = Ids(scope.ProfileIds) }).ToList();
            var ids = rows.Select(r => r.Id).ToList();
            var inputs = c.Query<(string GoalId, string Key, string Label, string Value, string? Unit)>(
                "SELECT goal_id, key, label, value, unit FROM goal_inputs WHERE goal_id IN @ids ORDER BY sort_order", new { ids }).ToLookup(i => i.GoalId);
            var deps = c.Query<(string GoalId, string DependsOn)>("SELECT goal_id, depends_on_goal_id FROM goal_dependencies WHERE goal_id IN @ids", new { ids }).ToLookup(d => d.GoalId);
            return rows.Select(r => new Goal(G(r.Id), G(r.ProfileId), r.Name, Enum.Parse<GoalKind>(r.Kind), MN(r.FixedTargetMinor), r.Expression, (int)(r.Version ?? 0),
                DN(r.TargetDate), (int)r.Priority, M(r.PlannedMonthlyMinor), GN(r.LinkedAccountId), M(r.ManualCurrentMinor), Dec(r.AnnualReturn),
                inputs[r.Id].Select(i => new GoalInput(i.Key, i.Label, Dec(i.Value), i.Unit)).ToList(),
                deps[r.Id].Select(d => G(d.DependsOn)).ToList(), E<GoalStatus>(r.Status), r.Notes)).ToList();
        });

    public Task<Goal> SaveGoalAsync(Goal g) =>
        _s.TransactAsync((c, tx) =>
        {
            var now = Now();
            var existing = c.QueryFirstOrDefault<(string? FormulaId, long? Version, string? Expression)>("""
                SELECT g.formula_id, f.current_version, fv.expression FROM goals g LEFT JOIN formulas f ON f.id = g.formula_id
                LEFT JOIN formula_versions fv ON fv.formula_id = f.id AND fv.version = f.current_version WHERE g.id = @id
                """, new { id = G(g.Id) }, tx);
            string? formulaId = existing.FormulaId;
            var version = (int)(existing.Version ?? 0);
            var expr = string.IsNullOrWhiteSpace(g.TargetFormula) ? null : g.TargetFormula.Trim();
            if (expr is not null && expr != existing.Expression)
            {
                if (formulaId is null)
                {
                    formulaId = G(Guid.CreateVersion7());
                    c.Execute("INSERT INTO formulas(id, profile_id, name, current_version, created_utc) VALUES (@id, @pid, @name, 0, @now)",
                        new { id = formulaId, pid = G(g.ProfileId), name = g.Name, now }, tx);
                }
                version++;
                c.Execute("INSERT INTO formula_versions(formula_id, version, expression, created_utc) VALUES (@f, @v, @e, @now)", new { f = formulaId, v = version, e = expr, now }, tx);
                c.Execute("UPDATE formulas SET current_version = @v WHERE id = @f", new { f = formulaId, v = version }, tx);
            }
            var keepFormula = expr is null ? null : formulaId;
            c.Execute("""
                INSERT INTO goals(id, profile_id, name, kind, fixed_target_minor, formula_id, target_date, priority, planned_monthly_minor, linked_account_id,
                                  manual_current_minor, annual_return, status, notes, created_utc, updated_utc)
                VALUES (@id, @pid, @name, @kind, @fixed, @formula, @date, @prio, @monthly, @linked, @manual, @ret, @status, @notes, @now, @now)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, kind = excluded.kind, fixed_target_minor = excluded.fixed_target_minor, formula_id = excluded.formula_id,
                  target_date = excluded.target_date, priority = excluded.priority, planned_monthly_minor = excluded.planned_monthly_minor,
                  linked_account_id = excluded.linked_account_id, manual_current_minor = excluded.manual_current_minor, annual_return = excluded.annual_return,
                  status = excluded.status, notes = excluded.notes, updated_utc = excluded.updated_utc
                """, new
            {
                id = G(g.Id), pid = G(g.ProfileId), name = g.Name.Trim(), kind = g.Kind.ToString(), @fixed = MN(g.FixedTarget), formula = keepFormula,
                date = DN(g.TargetDate), prio = g.Priority, monthly = M(g.PlannedMonthly), linked = GN(g.LinkedAccountId), manual = M(g.ManualCurrent),
                ret = Dec(g.AnnualReturn), status = E(g.Status), notes = g.Notes, now,
            }, tx);
            c.Execute("DELETE FROM goal_inputs WHERE goal_id = @id", new { id = G(g.Id) }, tx);
            var i = 0;
            foreach (var input in g.Inputs)
                c.Execute("INSERT INTO goal_inputs(goal_id, key, label, value, unit, sort_order) VALUES (@g, @k, @l, @v, @u, @s)",
                    new { g = G(g.Id), k = input.Key, l = input.Label, v = Dec(input.Value), u = input.Unit, s = i++ }, tx);
            c.Execute("DELETE FROM goal_dependencies WHERE goal_id = @id", new { id = G(g.Id) }, tx);
            foreach (var d in g.DependsOn)
                c.Execute("INSERT INTO goal_dependencies(goal_id, depends_on_goal_id) VALUES (@g, @d)", new { g = G(g.Id), d = G(d) }, tx);
            SqliteLedgerStore.Audit(c, tx, g.ProfileId, "goal", g.Id.ToString(), "update", expr is not null && expr != existing.Expression ? $"Goal saved (formula v{version})" : "Goal saved");
            return g with { TargetFormula = expr, FormulaVersion = expr is null ? 0 : version };
        });

    public Task<IReadOnlyList<FormulaVersion>> FormulaHistoryAsync(Guid goalId) =>
        _s.RunAsync<IReadOnlyList<FormulaVersion>>(c => c.Query<(long Version, string Expression, string Created)>("""
                SELECT fv.version, fv.expression, fv.created_utc FROM formula_versions fv JOIN goals g ON g.formula_id = fv.formula_id
                WHERE g.id = @id ORDER BY fv.version DESC
                """, new { id = G(goalId) })
            .Select(r => new FormulaVersion((int)r.Version, r.Expression, DateTimeOffset.Parse(r.Created, System.Globalization.CultureInfo.InvariantCulture))).ToList());

    public Task<IReadOnlyList<GoalContribution>> ContributionsAsync(Guid goalId) =>
        _s.RunAsync<IReadOnlyList<GoalContribution>>(c => c.Query<(string Id, string GoalId, string Date, long Amount, string? Note)>(
                "SELECT id, goal_id, date, amount_minor, note FROM goal_contributions WHERE goal_id = @g ORDER BY date DESC", new { g = G(goalId) })
            .Select(r => new GoalContribution(G(r.Id), G(r.GoalId), D(r.Date), M(r.Amount), r.Note)).ToList());

    public Task AddContributionAsync(GoalContribution x) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("INSERT INTO goal_contributions(id, goal_id, date, amount_minor, note, created_utc) VALUES (@id, @g, @d, @a, @n, @now)",
                new { id = G(x.Id), g = G(x.GoalId), d = D(x.Date), a = M(x.Amount), n = x.Note, now = Now() }, tx);
            SqliteLedgerStore.Audit(c, tx, null, "goal", x.GoalId.ToString(), "update", "Contribution recorded");
            return true;
        });

    public Task<decimal> ContributionTotalAsync(Guid goalId) =>
        _s.RunAsync(c => M(c.QuerySingle<long>("SELECT coalesce(sum(amount_minor), 0) FROM goal_contributions WHERE goal_id = @g", new { g = G(goalId) })));

    // ======================= Snapshots & layouts =======================

    public Task AddSnapshotAsync(CalculationSnapshot s) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO calculation_snapshots(id, profile_id, subject_type, subject_id, calc_name, calc_version, label, inputs_json, outputs_json, created_utc)
            VALUES (@id, @pid, @st, @sid, @name, @ver, @label, @inputs, @outputs, @created)
            """, new { id = G(s.Id), pid = GN(s.ProfileId), st = s.SubjectType, sid = s.SubjectId, name = s.CalcName, ver = s.CalcVersion, label = s.Label,
            inputs = s.InputsJson, outputs = s.OutputsJson, created = s.CreatedUtc.ToString("O") }));

    public Task<IReadOnlyList<CalculationSnapshot>> SnapshotsAsync(string subjectType, string subjectId, int limit = 50) =>
        _s.RunAsync<IReadOnlyList<CalculationSnapshot>>(c => c.Query<(string Id, string? Pid, string St, string Sid, string Name, string Ver, string? Label, string Inputs, string Outputs, string Created)>(
                "SELECT id, profile_id, subject_type, subject_id, calc_name, calc_version, label, inputs_json, outputs_json, created_utc FROM calculation_snapshots " +
                "WHERE subject_type = @t AND subject_id = @s ORDER BY created_utc DESC LIMIT @limit", new { t = subjectType, s = subjectId, limit })
            .Select(r => new CalculationSnapshot(G(r.Id), GN(r.Pid), r.St, r.Sid, r.Name, r.Ver, r.Label, r.Inputs, r.Outputs,
                DateTimeOffset.Parse(r.Created, System.Globalization.CultureInfo.InvariantCulture))).ToList());

    public Task<IReadOnlyList<DashboardLayout>> LayoutsAsync(string scopeKey) =>
        _s.RunAsync<IReadOnlyList<DashboardLayout>>(c => c.Query<(string Id, string Scope, string Name, string Json, long Active)>(
                "SELECT id, scope_key, name, layout_json, is_active FROM dashboard_layouts WHERE scope_key = @k ORDER BY name", new { k = scopeKey })
            .Select(r => new DashboardLayout(G(r.Id), r.Scope, r.Name, r.Json, r.Active == 1)).ToList());

    public Task SaveLayoutAsync(DashboardLayout l) =>
        _s.TransactAsync((c, tx) =>
        {
            if (l.IsActive) c.Execute("UPDATE dashboard_layouts SET is_active = 0 WHERE scope_key = @k", new { k = l.ScopeKey }, tx);
            c.Execute("""
                INSERT INTO dashboard_layouts(id, scope_key, name, layout_json, is_active, created_utc, updated_utc) VALUES (@id, @k, @n, @j, @a, @now, @now)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, layout_json = excluded.layout_json, is_active = excluded.is_active, updated_utc = excluded.updated_utc
                """, new { id = G(l.Id), k = l.ScopeKey, n = l.Name, j = l.LayoutJson, a = l.IsActive ? 1 : 0, now = Now() }, tx);
            return true;
        });

    public Task DeleteLayoutAsync(Guid id) => _s.RunAsync(c => c.Execute("DELETE FROM dashboard_layouts WHERE id = @id", new { id = G(id) }));
}
