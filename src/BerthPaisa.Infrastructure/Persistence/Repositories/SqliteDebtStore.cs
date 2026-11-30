// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.PublicData;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SqliteDebtStore : IDebtStore
{
    private readonly WorkspaceSession _s;

    public SqliteDebtStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    private sealed class CardRow
    {
        public string AccountId { get; set; } = "";
        public string? Issuer { get; set; }
        public string? Network { get; set; }
        public string PurchaseApr { get; set; } = "0";
        public string? CashApr { get; set; }
        public string? PenaltyApr { get; set; }
        public string? IntroApr { get; set; }
        public string? IntroEnds { get; set; }
        public long? ClosingDay { get; set; }
        public long? DueDay { get; set; }
        public long? StatementBalanceMinor { get; set; }
        public string? StatementDate { get; set; }
        public long? MinimumDueMinor { get; set; }
        public long MinFloorMinor { get; set; }
        public string MinPercent { get; set; } = "0.01";
        public long MinPlusInterest { get; set; }
        public long AnnualFeeMinor { get; set; }
        public long? AnnualFeeMonth { get; set; }
        public string RewardKind { get; set; } = "none";
        public string BaseRewardRate { get; set; } = "0";
        public string PointValueCents { get; set; } = "1";
        public string RewardRulesJson { get; set; } = "[]";
        public long PaidInFullLastCycle { get; set; }
        public string? Notes { get; set; }
    }

    public Task<CreditCardTerms?> CardTermsAsync(Guid accountId) =>
        _s.RunAsync(c =>
        {
            var r = c.QueryFirstOrDefault<CardRow>("SELECT * FROM credit_cards WHERE account_id = @id", new { id = G(accountId) });
            if (r is null) return null;
            List<RewardRule> rules;
            try { rules = JsonSerializer.Deserialize<List<RewardRule>>(r.RewardRulesJson) ?? []; }
            catch (JsonException) { rules = []; }
            return new CreditCardTerms(G(r.AccountId), r.Issuer, r.Network, Dec(r.PurchaseApr), DecN(r.CashApr), DecN(r.PenaltyApr), DecN(r.IntroApr), DN(r.IntroEnds),
                (int?)r.ClosingDay, (int?)r.DueDay, MN(r.StatementBalanceMinor), DN(r.StatementDate), MN(r.MinimumDueMinor),
                new MinimumPaymentRule(M(r.MinFloorMinor), Dec(r.MinPercent), r.MinPlusInterest == 1), M(r.AnnualFeeMinor), (int?)r.AnnualFeeMonth,
                E<RewardKind>(r.RewardKind), Dec(r.BaseRewardRate), Dec(r.PointValueCents), rules, r.PaidInFullLastCycle == 1, r.Notes);
        });

    public Task SaveCardTermsAsync(CreditCardTerms t) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("""
                INSERT INTO credit_cards(account_id, issuer, network, purchase_apr, cash_apr, penalty_apr, intro_apr, intro_ends, closing_day, due_day, statement_balance_minor,
                    statement_date, minimum_due_minor, min_floor_minor, min_percent, min_plus_interest, annual_fee_minor, annual_fee_month, reward_kind, base_reward_rate,
                    point_value_cents, reward_rules_json, paid_in_full_last_cycle, notes, updated_utc)
                VALUES (@acc, @issuer, @network, @apr, @cash, @penalty, @intro, @introEnds, @closing, @due, @sb, @sd, @md, @floor, @pct, @plus, @fee, @feeMonth, @rk, @rate, @pv, @rules, @pif, @notes, @now)
                ON CONFLICT(account_id) DO UPDATE SET issuer = excluded.issuer, network = excluded.network, purchase_apr = excluded.purchase_apr, cash_apr = excluded.cash_apr,
                    penalty_apr = excluded.penalty_apr, intro_apr = excluded.intro_apr, intro_ends = excluded.intro_ends, closing_day = excluded.closing_day, due_day = excluded.due_day,
                    statement_balance_minor = excluded.statement_balance_minor, statement_date = excluded.statement_date, minimum_due_minor = excluded.minimum_due_minor,
                    min_floor_minor = excluded.min_floor_minor, min_percent = excluded.min_percent, min_plus_interest = excluded.min_plus_interest, annual_fee_minor = excluded.annual_fee_minor,
                    annual_fee_month = excluded.annual_fee_month, reward_kind = excluded.reward_kind, base_reward_rate = excluded.base_reward_rate, point_value_cents = excluded.point_value_cents,
                    reward_rules_json = excluded.reward_rules_json, paid_in_full_last_cycle = excluded.paid_in_full_last_cycle, notes = excluded.notes, updated_utc = excluded.updated_utc
                """, new
            {
                acc = G(t.AccountId), issuer = t.Issuer, network = t.Network, apr = Dec(t.PurchaseApr), cash = DecN(t.CashAdvanceApr), penalty = DecN(t.PenaltyApr),
                intro = DecN(t.IntroApr), introEnds = DN(t.IntroAprEnds), closing = t.StatementClosingDay, due = t.PaymentDueDay, sb = MN(t.StatementBalance), sd = DN(t.StatementDate),
                md = MN(t.MinimumPaymentDue), floor = M(t.MinimumRule.Floor), pct = Dec(t.MinimumRule.Percent), plus = t.MinimumRule.PlusInterest ? 1 : 0, fee = M(t.AnnualFee),
                feeMonth = t.AnnualFeeMonth, rk = E(t.RewardKind), rate = Dec(t.BaseRewardRate), pv = Dec(t.PointValueCents), rules = JsonSerializer.Serialize(t.RewardRules),
                pif = t.PaidInFullLastCycle ? 1 : 0, notes = t.Notes, now = Now(),
            }, tx);
            SqliteLedgerStore.Audit(c, tx, null, "card", t.AccountId.ToString(), "update", "Card terms saved");
            return true;
        });

    public Task<IReadOnlyList<CardBenefit>> BenefitsAsync(Guid accountId) =>
        _s.RunAsync<IReadOnlyList<CardBenefit>>(c => c.Query<(string Id, string Acc, string Name, long Value, long Used, long Est)>(
                "SELECT id, account_id, name, annual_value_minor, used_minor, is_estimate FROM card_benefits WHERE account_id = @a ORDER BY name", new { a = G(accountId) })
            .Select(r => new CardBenefit(G(r.Id), G(r.Acc), r.Name, M(r.Value), M(r.Used), r.Est == 1)).ToList());

    public Task SaveBenefitAsync(CardBenefit b) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO card_benefits(id, account_id, name, annual_value_minor, used_minor, is_estimate) VALUES (@id, @a, @n, @v, @u, @e)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, annual_value_minor = excluded.annual_value_minor, used_minor = excluded.used_minor, is_estimate = excluded.is_estimate
            """, new { id = G(b.Id), a = G(b.AccountId), n = b.Name, v = M(b.AnnualValue), u = M(b.UsedThisYear), e = b.IsEstimate ? 1 : 0 }));

    public Task DeleteBenefitAsync(Guid id) => _s.RunAsync(c => c.Execute("DELETE FROM card_benefits WHERE id = @id", new { id = G(id) }));

    public Task<IReadOnlyList<CardStatement>> StatementsAsync(Guid accountId) =>
        _s.RunAsync<IReadOnlyList<CardStatement>>(c => c.Query<(string Id, string Acc, string Closing, string Due, long Bal, long Min, long Int, long Fees)>(
                "SELECT id, account_id, closing_date, due_date, statement_balance_minor, minimum_due_minor, interest_minor, fees_minor FROM card_statements WHERE account_id = @a ORDER BY closing_date DESC",
                new { a = G(accountId) })
            .Select(r => new CardStatement(G(r.Id), G(r.Acc), D(r.Closing), D(r.Due), M(r.Bal), M(r.Min), M(r.Int), M(r.Fees))).ToList());

    public Task SaveStatementAsync(CardStatement s) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO card_statements(id, account_id, closing_date, due_date, statement_balance_minor, minimum_due_minor, interest_minor, fees_minor)
            VALUES (@id, @a, @c, @d, @b, @m, @i, @f)
            ON CONFLICT(id) DO UPDATE SET closing_date = excluded.closing_date, due_date = excluded.due_date, statement_balance_minor = excluded.statement_balance_minor,
              minimum_due_minor = excluded.minimum_due_minor, interest_minor = excluded.interest_minor, fees_minor = excluded.fees_minor
            """, new { id = G(s.Id), a = G(s.AccountId), c = D(s.ClosingDate), d = D(s.DueDate), b = M(s.StatementBalance), m = M(s.MinimumDue), i = M(s.InterestCharged), f = M(s.FeesCharged) }));

    private sealed class LoanRow
    {
        public string AccountId { get; set; } = "";
        public string? Lender { get; set; }
        public long OriginalPrincipalMinor { get; set; }
        public string Apr { get; set; } = "0";
        public long TermMonths { get; set; }
        public string OriginationDate { get; set; } = "";
        public string FirstPaymentDate { get; set; } = "";
        public long ScheduledPaymentMinor { get; set; }
        public long EscrowMinor { get; set; }
        public long FeesMinor { get; set; }
        public string? Notes { get; set; }
    }

    public Task<LoanTerms?> LoanAsync(Guid accountId) =>
        _s.RunAsync(c =>
        {
            var r = c.QueryFirstOrDefault<LoanRow>("SELECT * FROM loans WHERE account_id = @id", new { id = G(accountId) });
            return r is null ? null : new LoanTerms(G(r.AccountId), r.Lender, M(r.OriginalPrincipalMinor), Dec(r.Apr), (int)r.TermMonths, D(r.OriginationDate),
                D(r.FirstPaymentDate), M(r.ScheduledPaymentMinor), M(r.EscrowMinor), M(r.FeesMinor), r.Notes);
        });

    public Task SaveLoanAsync(LoanTerms l) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("""
                INSERT INTO loans(account_id, lender, original_principal_minor, apr, term_months, origination_date, first_payment_date, scheduled_payment_minor, escrow_minor, fees_minor, notes, updated_utc)
                VALUES (@a, @lender, @p, @apr, @term, @orig, @first, @pay, @escrow, @fees, @notes, @now)
                ON CONFLICT(account_id) DO UPDATE SET lender = excluded.lender, original_principal_minor = excluded.original_principal_minor, apr = excluded.apr,
                  term_months = excluded.term_months, origination_date = excluded.origination_date, first_payment_date = excluded.first_payment_date,
                  scheduled_payment_minor = excluded.scheduled_payment_minor, escrow_minor = excluded.escrow_minor, fees_minor = excluded.fees_minor, notes = excluded.notes,
                  updated_utc = excluded.updated_utc
                """, new
            {
                a = G(l.AccountId), lender = l.Lender, p = M(l.OriginalPrincipal), apr = Dec(l.Apr), term = l.TermMonths, orig = D(l.OriginationDate), first = D(l.FirstPaymentDate),
                pay = M(l.ScheduledPayment), escrow = M(l.EscrowMonthly), fees = M(l.Fees), notes = l.Notes, now = Now(),
            }, tx);
            SqliteLedgerStore.Audit(c, tx, null, "loan", l.AccountId.ToString(), "update", "Loan terms saved");
            return true;
        });
}

public sealed class SqlitePublicDataStore : IPublicDataStore
{
    private readonly WorkspaceSession _s;

    public SqlitePublicDataStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    public Task<CachedSeries?> SeriesAsync(string code, int recent = 60) =>
        _s.RunAsync(c =>
        {
            var head = c.QueryFirstOrDefault<(string Code, string? Url, string? Retrieved, string? Err, string? ErrUtc)>(
                "SELECT code, source_url, retrieved_utc, last_error, last_error_utc FROM public_series WHERE code = @c", new { c = code });
            if (head.Code is null) return null;
            var obs = c.Query<(string Date, string Value)>("SELECT date, value FROM public_observations WHERE code = @c ORDER BY date DESC LIMIT @n", new { c = code, n = recent })
                .Select(o => new PublicObservation(D(o.Date), Dec(o.Value))).Reverse().ToList();
            return new CachedSeries(code, obs.Count > 0 ? obs[^1].Date : null, obs.Count > 0 ? obs[^1].Value : null,
                head.Retrieved is null ? null : DateTimeOffset.Parse(head.Retrieved, System.Globalization.CultureInfo.InvariantCulture), head.Url, head.Err,
                head.ErrUtc is null ? null : DateTimeOffset.Parse(head.ErrUtc, System.Globalization.CultureInfo.InvariantCulture), obs);
        });

    public Task SaveObservationsAsync(string code, IReadOnlyList<PublicObservation> observations, string sourceUrl, DateTimeOffset retrievedUtc) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("""
                INSERT INTO public_series(code, provider, source_url, retrieved_utc, last_error, last_error_utc) VALUES (@c, 'fred', @u, @r, NULL, NULL)
                ON CONFLICT(code) DO UPDATE SET source_url = excluded.source_url, retrieved_utc = excluded.retrieved_utc, last_error = NULL, last_error_utc = NULL
                """, new { c = code, u = sourceUrl, r = retrievedUtc.ToString("O") }, tx);
            foreach (var o in observations)
                c.Execute("INSERT INTO public_observations(code, date, value) VALUES (@c, @d, @v) ON CONFLICT(code, date) DO UPDATE SET value = excluded.value",
                    new { c = code, d = D(o.Date), v = Dec(o.Value) }, tx);
            return true;
        });

    public Task RecordErrorAsync(string code, string error, DateTimeOffset utc) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO public_series(code, provider, last_error, last_error_utc) VALUES (@c, 'fred', @e, @t)
            ON CONFLICT(code) DO UPDATE SET last_error = excluded.last_error, last_error_utc = excluded.last_error_utc
            """, new { c = code, e = error, t = utc.ToString("O") }));

    public Task<IReadOnlyList<UserAssumption>> AssumptionsAsync() =>
        _s.RunAsync<IReadOnlyList<UserAssumption>>(c => c.Query<(string Key, string Value, string? Note, string Updated)>("SELECT key, value, note, updated_utc FROM user_assumptions")
            .Select(r => new UserAssumption(r.Key, Dec(r.Value), r.Note, DateTimeOffset.Parse(r.Updated, System.Globalization.CultureInfo.InvariantCulture))).ToList());

    public Task SetAssumptionAsync(string key, decimal? value, string? note) =>
        _s.RunAsync(c =>
        {
            if (value is null) c.Execute("DELETE FROM user_assumptions WHERE key = @k", new { k = key });
            else c.Execute("INSERT INTO user_assumptions(key, value, note, updated_utc) VALUES (@k, @v, @n, @t) ON CONFLICT(key) DO UPDATE SET value = excluded.value, note = excluded.note, updated_utc = excluded.updated_utc",
                new { k = key, v = Dec(value.Value), n = note, t = Now() });
        });
}
