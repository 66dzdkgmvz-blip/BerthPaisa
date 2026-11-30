// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text;
using System.Text.Json;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using Microsoft.Data.Sqlite;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SqliteLedgerStore : ILedgerStore
{
    private readonly WorkspaceSession _s;

    public SqliteLedgerStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    // ======================= Profiles =======================

    private sealed class ProfileRow
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Color { get; set; } = "";
        public long IsPrimary { get; set; }
        public long SortOrder { get; set; }
        public string? ArchivedUtc { get; set; }
    }

    public Task<IReadOnlyList<Profile>> ProfilesAsync(bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<Profile>>(c => c.Query<ProfileRow>(
                "SELECT id, name, kind, color, is_primary, sort_order, archived_utc FROM profiles" +
                (includeArchived ? "" : " WHERE archived_utc IS NULL") + " ORDER BY is_primary DESC, sort_order, name")
            .Select(r => new Profile(G(r.Id), r.Name, E<ProfileKind>(r.Kind), r.Color, r.IsPrimary == 1, (int)r.SortOrder, r.ArchivedUtc is not null))
            .ToList());

    public Task InsertProfileAsync(Profile p) =>
        _s.RunAsync(c => c.Execute(
            "INSERT INTO profiles(id, name, kind, color, is_primary, sort_order, created_utc) VALUES (@id, @name, @kind, @color, @primary, @sort, @now)",
            new { id = G(p.Id), name = p.Name, kind = E(p.Kind), color = p.Color, primary = p.IsPrimary ? 1 : 0, sort = p.SortOrder, now = Now() }));

    public Task UpdateProfileAsync(Profile p) =>
        _s.RunAsync(c => c.Execute(
            "UPDATE profiles SET name=@name, kind=@kind, color=@color, sort_order=@sort, archived_utc=CASE WHEN @archived=1 THEN coalesce(archived_utc, @now) ELSE NULL END WHERE id=@id",
            new { id = G(p.Id), name = p.Name, kind = E(p.Kind), color = p.Color, sort = p.SortOrder, archived = p.IsArchived ? 1 : 0, now = Now() }));

    // ======================= Accounts =======================

    private sealed class AccountRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string? Institution { get; set; }
        public string? Last4 { get; set; }
        public string Currency { get; set; } = "";
        public long OpeningBalanceMinor { get; set; }
        public string OpeningDate { get; set; } = "";
        public long? CreditLimitMinor { get; set; }
        public long IncludeInNetWorth { get; set; }
        public long IncludeInSafeToSpend { get; set; }
        public long SortOrder { get; set; }
        public string? Notes { get; set; }
        public string? ArchivedUtc { get; set; }

        public Account ToDomain() => new(G(Id), G(ProfileId), Name, Enum.Parse<AccountType>(Type), Institution, Last4, Currency,
            M(OpeningBalanceMinor), D(OpeningDate), MN(CreditLimitMinor), IncludeInNetWorth == 1, IncludeInSafeToSpend == 1,
            ArchivedUtc is not null, Notes, (int)SortOrder);
    }

    private const string AccountColumns =
        "a.id, a.profile_id, a.name, a.type, a.institution, a.last4, a.currency, a.opening_balance_minor, a.opening_date, a.credit_limit_minor, " +
        "a.include_in_net_worth, a.include_in_safe_to_spend, a.sort_order, a.notes, a.archived_utc";

    public Task<IReadOnlyList<Account>> AccountsAsync(ProfileScope scope, bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<Account>>(c => c.Query<AccountRow>(
                $"SELECT {AccountColumns} FROM accounts a WHERE a.profile_id IN @ids" + (includeArchived ? "" : " AND a.archived_utc IS NULL") +
                " ORDER BY a.sort_order, a.name", new { ids = Ids(scope.ProfileIds) })
            .Select(r => r.ToDomain()).ToList());

    public Task<Account?> AccountAsync(Guid id) =>
        _s.RunAsync(c => c.QueryFirstOrDefault<AccountRow>($"SELECT {AccountColumns} FROM accounts a WHERE a.id = @id", new { id = G(id) })?.ToDomain());

    public Task InsertAccountAsync(Account a) =>
        _s.RunAsync(c => c.Execute(
            "INSERT INTO accounts(id, profile_id, name, type, institution, last4, currency, opening_balance_minor, opening_date, credit_limit_minor, " +
            "include_in_net_worth, include_in_safe_to_spend, sort_order, notes, created_utc, updated_utc) VALUES " +
            "(@id, @pid, @name, @type, @inst, @last4, @cur, @open, @odate, @limit, @nw, @sts, @sort, @notes, @now, @now)",
            AccountParams(a)));

    public Task UpdateAccountAsync(Account a) =>
        _s.RunAsync(c => c.Execute(
            "UPDATE accounts SET name=@name, type=@type, institution=@inst, last4=@last4, opening_balance_minor=@open, opening_date=@odate, " +
            "credit_limit_minor=@limit, include_in_net_worth=@nw, include_in_safe_to_spend=@sts, sort_order=@sort, notes=@notes, updated_utc=@now, " +
            "archived_utc=CASE WHEN @archived=1 THEN coalesce(archived_utc, @now) ELSE NULL END WHERE id=@id AND profile_id=@pid",
            AccountParams(a)));

    private static object AccountParams(Account a) => new
    {
        id = G(a.Id), pid = G(a.ProfileId), name = a.Name, type = a.Type.ToString(), inst = a.Institution, last4 = a.Last4, cur = a.Currency,
        open = M(a.OpeningBalance), odate = D(a.OpeningDate), limit = MN(a.CreditLimit), nw = a.IncludeInNetWorth ? 1 : 0,
        sts = a.IncludeInSafeToSpend ? 1 : 0, sort = a.SortOrder, notes = a.Notes, now = Now(), archived = a.IsArchived ? 1 : 0,
    };

    public Task<IReadOnlyList<AccountWithBalance>> BalancesAsync(ProfileScope scope, DateOnly asOf, bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<AccountWithBalance>>(c =>
        {
            var accounts = c.Query<AccountRow>(
                $"SELECT {AccountColumns} FROM accounts a WHERE a.profile_id IN @ids" + (includeArchived ? "" : " AND a.archived_utc IS NULL") +
                " ORDER BY a.sort_order, a.name", new { ids = Ids(scope.ProfileIds) }).ToList();
            var sums = c.Query<(string AccountId, long Sum, string? Last, long Count)>(
                    "SELECT account_id, sum(amount_minor), max(date), count(*) FROM transactions " +
                    "WHERE deleted_utc IS NULL AND profile_id IN @ids AND date <= @asOf GROUP BY account_id",
                    new { ids = Ids(scope.ProfileIds), asOf = D(asOf) })
                .ToDictionary(x => x.AccountId);
            return accounts.Select(r =>
            {
                sums.TryGetValue(r.Id, out var s);
                return new AccountWithBalance(r.ToDomain(), M(r.OpeningBalanceMinor + s.Sum), DN(s.Last), (int)s.Count);
            }).ToList();
        });

    // ======================= Categories / counterparties / tags =======================

    private sealed class CategoryRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string? ParentId { get; set; }
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public long IsEssential { get; set; }
        public string? Color { get; set; }
        public string? ArchivedUtc { get; set; }
        public string? TaxTag { get; set; }
    }

    public Task<IReadOnlyList<Category>> CategoriesAsync(ProfileScope scope, bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<Category>>(c => c.Query<CategoryRow>(
                "SELECT id, profile_id, parent_id, name, kind, is_essential, color, archived_utc, tax_tag FROM categories WHERE profile_id IN @ids" +
                (includeArchived ? "" : " AND archived_utc IS NULL") + " ORDER BY kind DESC, sort_order, name", new { ids = Ids(scope.ProfileIds) })
            .Select(r => new Category(G(r.Id), G(r.ProfileId), GN(r.ParentId), r.Name, E<CategoryKind>(r.Kind), r.IsEssential == 1, r.Color, r.ArchivedUtc is not null, r.TaxTag))
            .ToList());

    public Task InsertCategoryAsync(Category x) =>
        _s.RunAsync(c => c.Execute(
            "INSERT INTO categories(id, profile_id, parent_id, name, kind, is_essential, color, tax_tag, created_utc) VALUES (@id, @pid, @parent, @name, @kind, @ess, @color, @tax, @now)",
            new { id = G(x.Id), pid = G(x.ProfileId), parent = GN(x.ParentId), name = x.Name, kind = E(x.Kind), ess = x.IsEssential ? 1 : 0, color = x.Color, tax = x.TaxTag, now = Now() }));

    public Task UpdateCategoryAsync(Category x) =>
        _s.RunAsync(c => c.Execute(
            "UPDATE categories SET name=@name, kind=@kind, is_essential=@ess, color=@color, parent_id=@parent, tax_tag=@tax, " +
            "archived_utc=CASE WHEN @archived=1 THEN coalesce(archived_utc, @now) ELSE NULL END WHERE id=@id AND profile_id=@pid",
            new { id = G(x.Id), pid = G(x.ProfileId), parent = GN(x.ParentId), name = x.Name, kind = E(x.Kind), ess = x.IsEssential ? 1 : 0, color = x.Color, tax = x.TaxTag, archived = x.IsArchived ? 1 : 0, now = Now() }));

    public Task<IReadOnlyList<Counterparty>> CounterpartiesAsync(ProfileScope scope) =>
        _s.RunAsync<IReadOnlyList<Counterparty>>(c => c.Query<(string Id, string ProfileId, string Name, string? Linked)>(
                "SELECT id, profile_id, name, linked_profile_id FROM counterparties WHERE profile_id IN @ids AND archived_utc IS NULL ORDER BY name",
                new { ids = Ids(scope.ProfileIds) })
            .Select(r => new Counterparty(G(r.Id), G(r.ProfileId), r.Name, GN(r.Linked))).ToList());

    public Task InsertCounterpartyAsync(Counterparty x) =>
        _s.RunAsync(c => c.Execute(
            "INSERT INTO counterparties(id, profile_id, name, linked_profile_id, created_utc) VALUES (@id, @pid, @name, @linked, @now)",
            new { id = G(x.Id), pid = G(x.ProfileId), name = x.Name, linked = GN(x.LinkedProfileId), now = Now() }));

    public Task<IReadOnlyList<string>> TagsAsync(ProfileScope scope) =>
        _s.RunAsync<IReadOnlyList<string>>(c => c.Query<string>("SELECT name FROM tags WHERE profile_id IN @ids ORDER BY name", new { ids = Ids(scope.ProfileIds) }).ToList());

    // ======================= Transactions =======================

    private sealed class TxRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string AccountName { get; set; } = "";
        public string Date { get; set; } = "";
        public long AmountMinor { get; set; }
        public string Currency { get; set; } = "";
        public string? Payee { get; set; }
        public string? Memo { get; set; }
        public string Kind { get; set; } = "";
        public string Status { get; set; } = "";
        public string? TransferGroupId { get; set; }
        public string? ImportBatchId { get; set; }
        public long SplitCount { get; set; }
        public string? FirstCategory { get; set; }
        public string? FirstParent { get; set; }
        public long HasOthers { get; set; }
        public string? TransferAccount { get; set; }
        public string? Tags { get; set; }
    }

    public Task<TransactionPage> QueryAsync(TransactionQuery q) =>
        _s.RunAsync(c =>
        {
            var (where, p) = BuildWhere(q);
            var order = q.Sort switch
            {
                TransactionSort.DateAsc => "t.date ASC, t.created_utc ASC",
                TransactionSort.AmountDesc => "abs(t.amount_minor) DESC, t.date DESC",
                TransactionSort.AmountAsc => "abs(t.amount_minor) ASC, t.date DESC",
                TransactionSort.Payee => "t.payee COLLATE NOCASE ASC, t.date DESC",
                _ => "t.date DESC, t.created_utc DESC",
            };
            p.Add("limit", Math.Clamp(q.Limit, 1, 2000));
            p.Add("offset", Math.Max(0, q.Offset));
            var rows = c.Query<TxRow>($"""
                SELECT t.id, t.profile_id, t.account_id, a.name AS account_name, t.date, t.amount_minor, t.currency, t.payee, t.memo, t.kind, t.status,
                       t.transfer_group_id, t.import_batch_id,
                       (SELECT count(*) FROM splits s WHERE s.transaction_id = t.id) AS split_count,
                       (SELECT c.name FROM splits s JOIN categories c ON c.id = s.category_id WHERE s.transaction_id = t.id ORDER BY s.sort_order LIMIT 1) AS first_category,
                       (SELECT pc.name FROM splits s JOIN categories c ON c.id = s.category_id JOIN categories pc ON pc.id = c.parent_id WHERE s.transaction_id = t.id ORDER BY s.sort_order LIMIT 1) AS first_parent,
                       EXISTS (SELECT 1 FROM splits s WHERE s.transaction_id = t.id AND s.owner = 'other') AS has_others,
                       (SELECT a2.name FROM transactions t2 JOIN accounts a2 ON a2.id = t2.account_id
                         WHERE t.transfer_group_id IS NOT NULL AND t2.transfer_group_id = t.transfer_group_id AND t2.id <> t.id AND t2.deleted_utc IS NULL LIMIT 1) AS transfer_account,
                       (SELECT group_concat(g.name, ', ') FROM transaction_tags tt JOIN tags g ON g.id = tt.tag_id WHERE tt.transaction_id = t.id) AS tags
                FROM transactions t JOIN accounts a ON a.id = t.account_id
                WHERE {where}
                ORDER BY {order}
                LIMIT @limit OFFSET @offset
                """, p).ToList();
            var totals = c.QuerySingle<(long Count, long In, long Out)>($"""
                SELECT count(*), coalesce(sum(CASE WHEN t.amount_minor > 0 THEN t.amount_minor END), 0), coalesce(sum(CASE WHEN t.amount_minor < 0 THEN -t.amount_minor END), 0)
                FROM transactions t WHERE {where}
                """, p);
            var list = rows.Select(r =>
            {
                var kind = E<TransactionKind>(r.Kind);
                var label = kind switch
                {
                    TransactionKind.Transfer => r.TransferAccount is null ? "Transfer" : (r.AmountMinor < 0 ? $"Transfer → {r.TransferAccount}" : $"Transfer ← {r.TransferAccount}"),
                    TransactionKind.Reimbursement => "Reimbursement",
                    TransactionKind.Adjustment => "Balance adjustment",
                    _ when r.SplitCount > 1 => $"Split · {r.SplitCount} lines",
                    _ when r.FirstCategory is null => "Uncategorized",
                    _ when r.FirstParent is not null => $"{r.FirstParent} › {r.FirstCategory}",
                    _ => r.FirstCategory,
                };
                return new TransactionRow(G(r.Id), G(r.ProfileId), G(r.AccountId), r.AccountName, D(r.Date), M(r.AmountMinor), r.Currency, r.Payee, r.Memo,
                    kind, E<TransactionStatus>(r.Status), label, (int)r.SplitCount, r.HasOthers == 1, GN(r.TransferGroupId), r.TransferAccount, r.Tags, GN(r.ImportBatchId));
            }).ToList();
            return new TransactionPage(list, (int)totals.Count, M(totals.In), M(totals.Out));
        });

    private static (string Where, DynamicParameters P) BuildWhere(TransactionQuery q)
    {
        var w = new StringBuilder("t.deleted_utc IS NULL AND t.profile_id IN @ids");
        var p = new DynamicParameters();
        p.Add("ids", Ids(q.Scope.ProfileIds));
        if (q.From is not null) { w.Append(" AND t.date >= @from"); p.Add("from", D(q.From.Value)); }
        if (q.To is not null) { w.Append(" AND t.date <= @to"); p.Add("to", D(q.To.Value)); }
        if (q.AccountIds is { Count: > 0 }) { w.Append(" AND t.account_id IN @acc"); p.Add("acc", Ids(q.AccountIds)); }
        if (q.Kinds is { Count: > 0 }) { w.Append(" AND t.kind IN @kinds"); p.Add("kinds", q.Kinds.Select(E).ToList()); }
        if (q.CategoryIds is { Count: > 0 })
        {
            w.Append(" AND EXISTS (SELECT 1 FROM splits s WHERE s.transaction_id = t.id AND s.category_id IN @cats)");
            p.Add("cats", Ids(q.CategoryIds));
        }
        if (q.UncategorizedOnly) w.Append(" AND t.kind = 'standard' AND EXISTS (SELECT 1 FROM splits s WHERE s.transaction_id = t.id AND s.category_id IS NULL)");
        if (q.SharedOnly) w.Append(" AND EXISTS (SELECT 1 FROM splits s WHERE s.transaction_id = t.id AND s.owner = 'other')");
        if (q.ImportBatchId is not null) { w.Append(" AND t.import_batch_id = @batch"); p.Add("batch", G(q.ImportBatchId.Value)); }
        if (q.MinAbsAmount is not null) { w.Append(" AND abs(t.amount_minor) >= @minAbs"); p.Add("minAbs", M(q.MinAbsAmount.Value)); }
        if (q.MaxAbsAmount is not null) { w.Append(" AND abs(t.amount_minor) <= @maxAbs"); p.Add("maxAbs", M(q.MaxAbsAmount.Value)); }
        if (!string.IsNullOrWhiteSpace(q.Tag))
        {
            w.Append(" AND EXISTS (SELECT 1 FROM transaction_tags tt JOIN tags g ON g.id = tt.tag_id WHERE tt.transaction_id = t.id AND g.name = @tag COLLATE NOCASE)");
            p.Add("tag", q.Tag.Trim());
        }
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            var fts = FtsQuery(q.Text);
            var amount = Domain.Money.MoneyMath.ParseUserAmount(q.Text);
            var clauses = new List<string>();
            if (fts is not null) { clauses.Add("t.rowid IN (SELECT rowid FROM transactions_fts WHERE transactions_fts MATCH @fts)"); p.Add("fts", fts); }
            if (amount is not null) { clauses.Add("abs(t.amount_minor) = @amt"); p.Add("amt", Math.Abs(M(amount.Value))); }
            clauses.Add("t.account_id IN (SELECT id FROM accounts WHERE name LIKE @like ESCAPE '\\')");
            // IN (subquery) is evaluated once and probed per row; a correlated EXISTS here cost ~0.5 s on 50,000 rows.
            clauses.Add("t.id IN (SELECT s.transaction_id FROM splits s JOIN categories c ON c.id = s.category_id WHERE c.name LIKE @like ESCAPE '\\')");
            p.Add("like", "%" + q.Text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
            w.Append(" AND (").Append(string.Join(" OR ", clauses)).Append(')');
        }
        return (w.ToString(), p);
    }

    private sealed class TxFullRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string Date { get; set; } = "";
        public long AmountMinor { get; set; }
        public string Currency { get; set; } = "";
        public string? Payee { get; set; }
        public string? Memo { get; set; }
        public string Kind { get; set; } = "";
        public string Status { get; set; } = "";
        public string? TransferGroupId { get; set; }
        public string? CounterpartyId { get; set; }
        public string? ImportBatchId { get; set; }
        public long? OriginalAmountMinor { get; set; }
        public string? OriginalCurrency { get; set; }
        public string? FxRate { get; set; }
        public string? FxDate { get; set; }
    }

    private sealed class SplitRow
    {
        public string Id { get; set; } = "";
        public string TransactionId { get; set; } = "";
        public string? CategoryId { get; set; }
        public long AmountMinor { get; set; }
        public string? Memo { get; set; }
        public string Owner { get; set; } = "";
        public string? CounterpartyId { get; set; }
        public string ReimbursementStatus { get; set; } = "";
    }

    private static IReadOnlyList<Transaction> LoadFull(SqliteConnection c, string whereSql, object param)
    {
        var heads = c.Query<TxFullRow>(
            "SELECT id, profile_id, account_id, date, amount_minor, currency, payee, memo, kind, status, transfer_group_id, counterparty_id, import_batch_id, " +
            "original_amount_minor, original_currency, fx_rate, fx_date FROM transactions t WHERE " + whereSql, param).ToList();
        if (heads.Count == 0) return [];
        var ids = heads.Select(h => h.Id).ToList();
        var splits = c.Query<SplitRow>(
                "SELECT id, transaction_id, category_id, amount_minor, memo, owner, counterparty_id, reimbursement_status FROM splits WHERE transaction_id IN @ids ORDER BY sort_order",
                new { ids })
            .ToLookup(s => s.TransactionId);
        var tags = c.Query<(string TransactionId, string Name)>(
                "SELECT tt.transaction_id, g.name FROM transaction_tags tt JOIN tags g ON g.id = tt.tag_id WHERE tt.transaction_id IN @ids", new { ids })
            .ToLookup(t => t.TransactionId, t => t.Name);
        return heads.Select(h => new Transaction(
            G(h.Id), G(h.ProfileId), G(h.AccountId), D(h.Date), M(h.AmountMinor), h.Currency, h.Payee, h.Memo, E<TransactionKind>(h.Kind),
            E<TransactionStatus>(h.Status),
            splits[h.Id].Select(s => new Split(G(s.Id), GN(s.CategoryId), M(s.AmountMinor), s.Memo, E<SplitOwner>(s.Owner), GN(s.CounterpartyId),
                E<ReimbursementStatus>(s.ReimbursementStatus))).ToList(),
            GN(h.TransferGroupId), GN(h.CounterpartyId), GN(h.ImportBatchId), tags[h.Id].ToList(),
            MN(h.OriginalAmountMinor), h.OriginalCurrency, DecN(h.FxRate), DN(h.FxDate))).ToList();
    }

    public Task<Transaction?> TransactionAsync(Guid id) =>
        _s.RunAsync(c => LoadFull(c, "t.id = @id AND t.deleted_utc IS NULL", new { id = G(id) }).FirstOrDefault());

    public Task<IReadOnlyList<Transaction>> TransferGroupAsync(Guid groupId) =>
        _s.RunAsync(c => LoadFull(c, "t.transfer_group_id = @g AND t.deleted_utc IS NULL", new { g = G(groupId) }));

    public Task InsertAsync(IReadOnlyList<Transaction> txs, string auditSummary, string auditAction = "create") =>
        _s.TransactAsync((c, tx) =>
        {
            foreach (var t in txs)
            {
                InsertCore(c, tx, t, importFingerprint: null);
                Audit(c, tx, t.ProfileId, "transaction", t.Id.ToString(), auditAction, auditSummary, null, Snapshot(t));
            }
            return true;
        });

    /// <summary>Used by the importer: inserts many rows in the caller's transaction.</summary>
    internal static void InsertCore(SqliteConnection c, SqliteTransaction tx, Transaction t, string? importFingerprint)
    {
        var now = Now();
        c.Execute(
            "INSERT INTO transactions(id, profile_id, account_id, date, amount_minor, currency, payee, memo, kind, status, transfer_group_id, counterparty_id, " +
            "import_batch_id, import_fingerprint, original_amount_minor, original_currency, fx_rate, fx_date, created_utc, updated_utc) VALUES " +
            "(@id, @pid, @acc, @date, @amt, @cur, @payee, @memo, @kind, @status, @tg, @cp, @batch, @fp, @oamt, @ocur, @fx, @fxd, @now, @now)",
            new
            {
                id = G(t.Id), pid = G(t.ProfileId), acc = G(t.AccountId), date = D(t.Date), amt = M(t.Amount), cur = t.Currency, payee = t.Payee, memo = t.Memo,
                kind = E(t.Kind), status = E(t.Status), tg = GN(t.TransferGroupId), cp = GN(t.CounterpartyId), batch = GN(t.ImportBatchId), fp = importFingerprint,
                oamt = MN(t.OriginalAmount), ocur = t.OriginalCurrency, fx = DecN(t.FxRate), fxd = DN(t.FxDate), now,
            }, tx);
        InsertChildren(c, tx, t);
    }

    private static void InsertChildren(SqliteConnection c, SqliteTransaction tx, Transaction t)
    {
        var i = 0;
        foreach (var s in t.Splits)
        {
            c.Execute(
                "INSERT INTO splits(id, transaction_id, category_id, amount_minor, memo, owner, counterparty_id, reimbursement_status, sort_order) VALUES " +
                "(@id, @tid, @cat, @amt, @memo, @owner, @cp, @rs, @sort)",
                new { id = G(s.Id), tid = G(t.Id), cat = GN(s.CategoryId), amt = M(s.Amount), memo = s.Memo, owner = E(s.Owner), cp = GN(s.CounterpartyId), rs = E(s.Reimbursement), sort = i++ }, tx);
        }
        foreach (var tag in t.Tags ?? [])
        {
            var tagId = c.QueryFirstOrDefault<string>("SELECT id FROM tags WHERE profile_id = @pid AND name = @name COLLATE NOCASE", new { pid = G(t.ProfileId), name = tag }, tx);
            if (tagId is null)
            {
                tagId = G(Guid.CreateVersion7());
                c.Execute("INSERT INTO tags(id, profile_id, name) VALUES (@id, @pid, @name)", new { id = tagId, pid = G(t.ProfileId), name = tag }, tx);
            }
            c.Execute("INSERT OR IGNORE INTO transaction_tags(transaction_id, tag_id) VALUES (@t, @g)", new { t = G(t.Id), g = tagId }, tx);
        }
    }

    public Task ReplaceAsync(IReadOnlyList<Transaction> txs, string auditSummary) =>
        _s.TransactAsync((c, tx) =>
        {
            foreach (var t in txs)
            {
                var before = LoadFullTx(c, tx, t.Id) ?? throw new InvalidOperationException("Transaction not found.");
                if (before.ProfileId != t.ProfileId) throw new InvalidOperationException("Transactions cannot move between profiles.");
                c.Execute(
                    "UPDATE transactions SET account_id=@acc, date=@date, amount_minor=@amt, payee=@payee, memo=@memo, kind=@kind, status=@status, " +
                    "transfer_group_id=@tg, updated_utc=@now WHERE id=@id AND profile_id=@pid",
                    new { id = G(t.Id), pid = G(t.ProfileId), acc = G(t.AccountId), date = D(t.Date), amt = M(t.Amount), payee = t.Payee, memo = t.Memo, kind = E(t.Kind), status = E(t.Status), tg = GN(t.TransferGroupId), now = Now() }, tx);
                // Preserve reimbursement allocations for splits that keep their id; drop splits that were removed.
                var keep = t.Splits.Select(s => G(s.Id)).ToList();
                c.Execute("DELETE FROM splits WHERE transaction_id = @tid AND id NOT IN @keep", new { tid = G(t.Id), keep }, tx);
                c.Execute("DELETE FROM transaction_tags WHERE transaction_id = @tid", new { tid = G(t.Id) }, tx);
                var i = 0;
                foreach (var s in t.Splits)
                {
                    c.Execute(
                        "INSERT INTO splits(id, transaction_id, category_id, amount_minor, memo, owner, counterparty_id, reimbursement_status, sort_order) VALUES " +
                        "(@id, @tid, @cat, @amt, @memo, @owner, @cp, @rs, @sort) ON CONFLICT(id) DO UPDATE SET category_id=excluded.category_id, amount_minor=excluded.amount_minor, " +
                        "memo=excluded.memo, owner=excluded.owner, counterparty_id=excluded.counterparty_id, reimbursement_status=excluded.reimbursement_status, sort_order=excluded.sort_order",
                        new { id = G(s.Id), tid = G(t.Id), cat = GN(s.CategoryId), amt = M(s.Amount), memo = s.Memo, owner = E(s.Owner), cp = GN(s.CounterpartyId), rs = E(s.Reimbursement), sort = i++ }, tx);
                }
                // Allocations to splits that are no longer someone else's share are removed (the receivable no longer exists).
                c.Execute("DELETE FROM reimbursement_allocations WHERE split_id IN (SELECT id FROM splits WHERE transaction_id = @tid AND owner = 'self')", new { tid = G(t.Id) }, tx);
                InsertChildren(c, tx, t with { Splits = [] });
                Audit(c, tx, t.ProfileId, "transaction", t.Id.ToString(), "update", auditSummary, Snapshot(before), Snapshot(t));
            }
            return true;
        });

    private static Transaction? LoadFullTx(SqliteConnection c, SqliteTransaction tx, Guid id)
    {
        // Dapper needs the transaction passed explicitly on a connection with an open transaction.
        var head = c.QueryFirstOrDefault<TxFullRow>(
            "SELECT id, profile_id, account_id, date, amount_minor, currency, payee, memo, kind, status, transfer_group_id, counterparty_id, import_batch_id, " +
            "original_amount_minor, original_currency, fx_rate, fx_date FROM transactions WHERE id = @id", new { id = G(id) }, tx);
        if (head is null) return null;
        var splits = c.Query<SplitRow>("SELECT id, transaction_id, category_id, amount_minor, memo, owner, counterparty_id, reimbursement_status FROM splits WHERE transaction_id = @id ORDER BY sort_order", new { id = G(id) }, tx);
        return new Transaction(G(head.Id), G(head.ProfileId), G(head.AccountId), D(head.Date), M(head.AmountMinor), head.Currency, head.Payee, head.Memo,
            E<TransactionKind>(head.Kind), E<TransactionStatus>(head.Status),
            splits.Select(s => new Split(G(s.Id), GN(s.CategoryId), M(s.AmountMinor), s.Memo, E<SplitOwner>(s.Owner), GN(s.CounterpartyId), E<ReimbursementStatus>(s.ReimbursementStatus))).ToList(),
            GN(head.TransferGroupId), GN(head.CounterpartyId), GN(head.ImportBatchId));
    }

    public Task SoftDeleteAsync(IReadOnlyList<Guid> ids, string auditSummary) =>
        _s.TransactAsync((c, tx) =>
        {
            var now = Now();
            foreach (var id in ids)
            {
                var pid = c.QueryFirstOrDefault<string>("SELECT profile_id FROM transactions WHERE id = @id", new { id = G(id) }, tx);
                c.Execute("UPDATE transactions SET deleted_utc = @now WHERE id = @id AND deleted_utc IS NULL", new { id = G(id), now }, tx);
                Audit(c, tx, GN(pid), "transaction", id.ToString(), "delete", auditSummary);
            }
            return true;
        });

    public Task RestoreAsync(IReadOnlyList<Guid> ids, string auditSummary) =>
        _s.TransactAsync((c, tx) =>
        {
            foreach (var id in ids)
            {
                var pid = c.QueryFirstOrDefault<string>("SELECT profile_id FROM transactions WHERE id = @id", new { id = G(id) }, tx);
                c.Execute("UPDATE transactions SET deleted_utc = NULL WHERE id = @id", new { id = G(id) }, tx);
                Audit(c, tx, GN(pid), "transaction", id.ToString(), "restore", auditSummary);
            }
            return true;
        });

    public Task<int> SetCategoryAsync(IReadOnlyList<Guid> transactionIds, Guid? categoryId, ProfileScope scope) =>
        _s.TransactAsync((c, tx) =>
        {
            if (categoryId is not null)
            {
                var catProfile = c.QueryFirstOrDefault<string>("SELECT profile_id FROM categories WHERE id = @id", new { id = G(categoryId.Value) }, tx);
                if (catProfile is null || !scope.Includes(G(catProfile))) throw new InvalidOperationException("Category is outside the current profile.");
            }
            var changed = 0;
            foreach (var id in transactionIds)
            {
                // Only single-line standard transactions owned by the category's profile are bulk-recategorised; splits are edited individually.
                changed += c.Execute(
                    "UPDATE splits SET category_id = @cat WHERE transaction_id = @id AND (SELECT count(*) FROM splits s2 WHERE s2.transaction_id = @id) = 1 " +
                    "AND transaction_id IN (SELECT id FROM transactions WHERE id = @id AND kind = 'standard' AND deleted_utc IS NULL AND profile_id IN @ids " +
                    "AND (@cat IS NULL OR profile_id = (SELECT profile_id FROM categories WHERE id = @cat)))",
                    new { id = G(id), cat = GN(categoryId), ids = Ids(scope.ProfileIds) }, tx);
            }
            Audit(c, tx, null, "transaction", "bulk", "update", $"Category changed on {changed} transaction(s)");
            return changed;
        });

    // ======================= Aggregates =======================

    private sealed class MonthFlowRow : FlowRow
    {
        public string Ym { get; set; } = "";
    }

    private class FlowRow
    {
        public string Kind { get; set; } = "";
        public string? CategoryKind { get; set; }
        public long AmountMinor { get; set; }
        public string Owner { get; set; } = "";
        public string ReimbursementStatus { get; set; } = "";
        public long IsEssential { get; set; }
    }

    private const string FlowSelect = """
        t.kind, c.kind AS category_kind, sum(s.amount_minor) AS amount_minor, s.owner, s.reimbursement_status, coalesce(c.is_essential, 0) AS is_essential
        FROM splits s
        JOIN transactions t ON t.id = s.transaction_id
        LEFT JOIN categories c ON c.id = s.category_id
        WHERE t.deleted_utc IS NULL AND t.profile_id IN @ids AND t.date >= @from AND t.date <= @to
        """;

    // Grouping includes the sign so non-linear rules (uncategorised inflow vs outflow, transfer in vs out) stay exact.
    private const string FlowGroup = "t.kind, c.kind, s.owner, s.reimbursement_status, coalesce(c.is_essential, 0), (s.amount_minor > 0)";

    private static FlowLine ToLine(FlowRow r) => new(E<TransactionKind>(r.Kind), r.CategoryKind is null ? null : E<CategoryKind>(r.CategoryKind),
        M(r.AmountMinor), E<SplitOwner>(r.Owner), E<ReimbursementStatus>(r.ReimbursementStatus), r.IsEssential == 1);

    public Task<IReadOnlyList<FlowLine>> FlowLinesAsync(ProfileScope scope, DateOnly from, DateOnly to, IReadOnlyList<Guid>? accountIds = null) =>
        _s.RunAsync<IReadOnlyList<FlowLine>>(c => c.Query<FlowRow>(
                $"SELECT {FlowSelect}" + (accountIds is { Count: > 0 } ? " AND t.account_id IN @acc" : "") + $" GROUP BY {FlowGroup}",
                new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to), acc = accountIds is null ? null : Ids(accountIds) })
            .Select(ToLine).ToList());

    public Task<IReadOnlyList<(int Year, int Month, FlowLine Line)>> MonthlyFlowLinesAsync(ProfileScope scope, DateOnly from, DateOnly to) =>
        _s.RunAsync<IReadOnlyList<(int, int, FlowLine)>>(c =>
        {
            var rows = c.Query<MonthFlowRow>($"SELECT substr(t.date, 1, 7) AS ym, {FlowSelect} GROUP BY ym, {FlowGroup}",
                new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to) });
            return rows.Select(r => (int.Parse(r.Ym[..4]), int.Parse(r.Ym[5..7]), ToLine(r))).ToList();
        });

    public Task<IReadOnlyList<CategoryUsage>> SpendingByCategoryAsync(ProfileScope scope, DateOnly from, DateOnly to, bool personalOnly) =>
        _s.RunAsync<IReadOnlyList<CategoryUsage>>(c => c.Query<(string? CategoryId, long Spend)>($"""
                SELECT s.category_id, -sum(s.amount_minor)
                FROM splits s JOIN transactions t ON t.id = s.transaction_id LEFT JOIN categories c ON c.id = s.category_id
                WHERE t.deleted_utc IS NULL AND t.profile_id IN @ids AND t.date >= @from AND t.date <= @to AND t.kind = 'standard'
                  AND (c.kind = 'expense' OR (c.id IS NULL AND s.amount_minor < 0))
                  {(personalOnly ? "AND NOT (s.owner = 'other' AND s.reimbursement_status <> 'forgiven')" : "")}
                GROUP BY s.category_id
                """, new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to) })
            .Select(r => new CategoryUsage(r.CategoryId is null ? Guid.Empty : G(r.CategoryId), M(r.Spend))).ToList());

    public Task<IReadOnlyList<CategoryUsage>> IncomeByCategoryAsync(ProfileScope scope, DateOnly from, DateOnly to) =>
        _s.RunAsync<IReadOnlyList<CategoryUsage>>(c => c.Query<(string? CategoryId, long Amount)>("""
                SELECT s.category_id, sum(s.amount_minor)
                FROM splits s JOIN transactions t ON t.id = s.transaction_id LEFT JOIN categories c ON c.id = s.category_id
                WHERE t.deleted_utc IS NULL AND t.profile_id IN @ids AND t.date >= @from AND t.date <= @to AND t.kind = 'standard'
                  AND (c.kind = 'income' OR (c.id IS NULL AND s.amount_minor > 0))
                GROUP BY s.category_id
                """, new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to) })
            .Select(r => new CategoryUsage(r.CategoryId is null ? Guid.Empty : G(r.CategoryId), M(r.Amount))).ToList());

    public Task<IReadOnlyList<(string Payee, decimal Amount, int Count)>> TopPayeesAsync(ProfileScope scope, DateOnly from, DateOnly to, int limit) =>
        _s.RunAsync<IReadOnlyList<(string, decimal, int)>>(c => c.Query<(string Payee, long Spend, long Count)>("""
                SELECT t.payee, -sum(t.amount_minor), count(*) FROM transactions t
                WHERE t.deleted_utc IS NULL AND t.profile_id IN @ids AND t.date >= @from AND t.date <= @to AND t.kind = 'standard' AND t.amount_minor < 0 AND t.payee IS NOT NULL
                GROUP BY t.payee COLLATE NOCASE ORDER BY 2 DESC LIMIT @limit
                """, new { ids = Ids(scope.ProfileIds), from = D(from), to = D(to), limit })
            .Select(r => (r.Payee, M(r.Spend), (int)r.Count)).ToList());

    public Task<IReadOnlyList<Suggestions.History>> PayeeHistoryAsync(ProfileScope scope, int limit) =>
        _s.RunAsync<IReadOnlyList<Suggestions.History>>(c => c.Query<(string Payee, string? CategoryId, string AccountId, string Date)>("""
                SELECT t.payee, s.category_id, t.account_id, t.date FROM transactions t JOIN splits s ON s.transaction_id = t.id
                WHERE t.deleted_utc IS NULL AND t.profile_id IN @ids AND t.kind = 'standard' AND t.payee IS NOT NULL
                ORDER BY t.date DESC LIMIT @limit
                """, new { ids = Ids(scope.ProfileIds), limit })
            .Select(r => new Suggestions.History(r.Payee, GN(r.CategoryId), G(r.AccountId), D(r.Date))).ToList());

    public Task<IReadOnlyList<(DateOnly Date, decimal Balance)>> BalanceHistoryAsync(Guid accountId, DateOnly from, DateOnly to) =>
        _s.RunAsync<IReadOnlyList<(DateOnly, decimal)>>(c =>
        {
            var opening = c.QuerySingle<long>("SELECT opening_balance_minor FROM accounts WHERE id = @id", new { id = G(accountId) });
            var before = c.QuerySingle<long>("SELECT coalesce(sum(amount_minor), 0) FROM transactions WHERE account_id = @id AND deleted_utc IS NULL AND date < @from",
                new { id = G(accountId), from = D(from) });
            var daily = c.Query<(string Date, long Sum)>(
                "SELECT date, sum(amount_minor) FROM transactions WHERE account_id = @id AND deleted_utc IS NULL AND date >= @from AND date <= @to GROUP BY date ORDER BY date",
                new { id = G(accountId), from = D(from), to = D(to) });
            var running = opening + before;
            var points = new List<(DateOnly, decimal)> { (from, M(running)) };
            foreach (var d in daily)
            {
                running += d.Sum;
                points.Add((D(d.Date), M(running)));
            }
            if (points[^1].Item1 < to) points.Add((to, M(running)));   // carry the balance to the end of the period
            return points;
        });

    // ======================= Reimbursements =======================

    public Task<IReadOnlyList<ReceivableSplit>> ReceivablesAsync(ProfileScope scope) =>
        _s.RunAsync<IReadOnlyList<ReceivableSplit>>(c => c.Query<(string SplitId, string CounterpartyId, string Date, long Amount, string Status)>("""
                SELECT s.id, s.counterparty_id, t.date, -s.amount_minor, s.reimbursement_status FROM splits s JOIN transactions t ON t.id = s.transaction_id
                WHERE s.owner = 'other' AND t.deleted_utc IS NULL AND t.profile_id IN @ids
                """, new { ids = Ids(scope.ProfileIds) })
            .Select(r => new ReceivableSplit(G(r.SplitId), G(r.CounterpartyId), D(r.Date), M(r.Amount), E<ReimbursementStatus>(r.Status))).ToList());

    public Task<IReadOnlyList<ReimbursementAllocation>> AllocationsAsync(ProfileScope scope) =>
        _s.RunAsync<IReadOnlyList<ReimbursementAllocation>>(c => c.Query<(string Txn, string Split, long Amount)>("""
                SELECT ra.reimbursement_txn_id, ra.split_id, ra.amount_minor FROM reimbursement_allocations ra
                JOIN transactions r ON r.id = ra.reimbursement_txn_id
                JOIN splits s ON s.id = ra.split_id JOIN transactions t ON t.id = s.transaction_id
                WHERE r.deleted_utc IS NULL AND t.deleted_utc IS NULL AND r.profile_id IN @ids
                """, new { ids = Ids(scope.ProfileIds) })
            .Select(r => new ReimbursementAllocation(G(r.Txn), G(r.Split), M(r.Amount))).ToList());

    public Task InsertReimbursementAsync(Transaction t, IReadOnlyList<ReimbursementAllocation> allocations) =>
        _s.TransactAsync((c, tx) =>
        {
            InsertCore(c, tx, t, null);
            foreach (var a in allocations)
                c.Execute("INSERT INTO reimbursement_allocations(id, reimbursement_txn_id, split_id, amount_minor) VALUES (@id, @t, @s, @a)",
                    new { id = G(Guid.CreateVersion7()), t = G(a.ReimbursementTransactionId), s = G(a.SplitId), a = M(a.Amount) }, tx);
            Audit(c, tx, t.ProfileId, "transaction", t.Id.ToString(), "create", $"Reimbursement recorded and applied to {allocations.Count} shared item(s)", null, Snapshot(t));
            return true;
        });

    public Task SetReimbursementStatusAsync(Guid splitId, ReimbursementStatus status) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("UPDATE splits SET reimbursement_status = @st, requested_on = CASE WHEN @st = 'requested' THEN @today ELSE requested_on END WHERE id = @id AND owner = 'other'",
                new { id = G(splitId), st = E(status), today = D(DateOnly.FromDateTime(DateTime.Today)) }, tx);
            Audit(c, tx, null, "split", splitId.ToString(), "update", $"Shared item marked {status.ToString().ToLowerInvariant()}");
            return true;
        });

    // ======================= Audit =======================

    public Task<IReadOnlyList<AuditEntry>> AuditAsync(string? entityId, int limit) =>
        _s.RunAsync<IReadOnlyList<AuditEntry>>(c => c.Query<(long Id, string Occurred, string? Profile, string Type, string Entity, string Action, string Summary, string? Before, string? After)>(
                "SELECT id, occurred_utc, profile_id, entity_type, entity_id, action, summary, before_json, after_json FROM audit_log " +
                (entityId is null ? "" : "WHERE entity_id = @e ") + "ORDER BY id DESC LIMIT @limit", new { e = entityId, limit })
            .Select(r => new AuditEntry(r.Id, DateTimeOffset.Parse(r.Occurred, System.Globalization.CultureInfo.InvariantCulture), GN(r.Profile), r.Type, r.Entity, r.Action, r.Summary, r.Before, r.After)).ToList());

    public Task AppendAuditAsync(Guid? profileId, string entityType, string entityId, string action, string summary, string? before = null, string? after = null) =>
        _s.RunAsync(c => Audit(c, null, profileId, entityType, entityId, action, summary, before, after));

    internal static void Audit(SqliteConnection c, SqliteTransaction? tx, Guid? profileId, string type, string id, string action, string summary, string? before = null, string? after = null) =>
        c.Execute("INSERT INTO audit_log(occurred_utc, profile_id, entity_type, entity_id, action, summary, before_json, after_json) VALUES (@now, @pid, @type, @id, @action, @summary, @before, @after)",
            new { now = Now(), pid = GN(profileId), type, id, action, summary, before, after }, tx);

    /// <summary>Minimal snapshot for audit/undo: the economically meaningful fields only.</summary>
    internal static string Snapshot(Transaction t) => JsonSerializer.Serialize(new
    {
        account = t.AccountId, date = D(t.Date), amount = t.Amount, payee = t.Payee, kind = E(t.Kind),
        lines = t.Splits.Select(s => new { cat = s.CategoryId, amount = s.Amount, owner = E(s.Owner) }),
    });
}
