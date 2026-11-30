// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Application.Ledger;

/// <summary>
/// Which profiles a query may see. Every profile-scoped read and write goes through a scope,
/// so one profile's data can never be returned as another's.
/// </summary>
public sealed record ProfileScope(IReadOnlyList<Guid> ProfileIds, bool IsAllProfiles)
{
    public static ProfileScope Single(Guid id) => new([id], false);
    public static ProfileScope All(IEnumerable<Guid> ids) => new(ids.ToList(), true);
    public bool Includes(Guid profileId) => ProfileIds.Contains(profileId);
}

public enum TransactionSort { DateDesc, DateAsc, AmountDesc, AmountAsc, Payee }

public sealed record TransactionQuery
{
    public required ProfileScope Scope { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public IReadOnlyList<Guid>? AccountIds { get; init; }
    public IReadOnlyList<Guid>? CategoryIds { get; init; }
    public IReadOnlyList<TransactionKind>? Kinds { get; init; }
    public string? Text { get; init; }
    public decimal? MinAbsAmount { get; init; }
    public decimal? MaxAbsAmount { get; init; }
    public bool UncategorizedOnly { get; init; }
    public bool SharedOnly { get; init; }
    public Guid? ImportBatchId { get; init; }
    public string? Tag { get; init; }
    public TransactionSort Sort { get; init; } = TransactionSort.DateDesc;
    public int Offset { get; init; }
    public int Limit { get; init; } = 200;
}

public sealed record TransactionRow(
    Guid Id, Guid ProfileId, Guid AccountId, string AccountName, DateOnly Date, decimal Amount, string Currency,
    string? Payee, string? Memo, TransactionKind Kind, TransactionStatus Status, string CategoryLabel, int SplitCount,
    bool HasOthersShare, Guid? TransferGroupId, string? TransferAccountName, string? Tags, Guid? ImportBatchId);

public sealed record TransactionPage(IReadOnlyList<TransactionRow> Rows, int TotalCount, decimal TotalInflow, decimal TotalOutflow);

public sealed record AccountWithBalance(Account Account, decimal Balance, DateOnly? LastActivity, int TransactionCount);

public sealed record CategoryUsage(Guid CategoryId, decimal Amount);

public sealed record MonthlyFlow(int Year, int Month, CashFlowSummary Summary);

public sealed record AuditEntry(long Id, DateTimeOffset OccurredUtc, Guid? ProfileId, string EntityType, string EntityId, string Action, string Summary, string? BeforeJson, string? AfterJson);

/// <summary>Persistence port for the ledger. Implemented in Infrastructure over the encrypted database.</summary>
public interface ILedgerStore
{
    // Profiles
    Task<IReadOnlyList<Profile>> ProfilesAsync(bool includeArchived = false);
    Task InsertProfileAsync(Profile p);
    Task UpdateProfileAsync(Profile p);

    // Accounts
    Task<IReadOnlyList<Account>> AccountsAsync(ProfileScope scope, bool includeArchived = false);
    Task<Account?> AccountAsync(Guid id);
    Task InsertAccountAsync(Account a);
    Task UpdateAccountAsync(Account a);
    Task<IReadOnlyList<AccountWithBalance>> BalancesAsync(ProfileScope scope, DateOnly asOf, bool includeArchived = false);

    // Categories & counterparties & tags
    Task<IReadOnlyList<Category>> CategoriesAsync(ProfileScope scope, bool includeArchived = false);
    Task InsertCategoryAsync(Category c);
    Task UpdateCategoryAsync(Category c);
    Task<IReadOnlyList<Counterparty>> CounterpartiesAsync(ProfileScope scope);
    Task InsertCounterpartyAsync(Counterparty c);
    Task<IReadOnlyList<string>> TagsAsync(ProfileScope scope);

    // Transactions
    Task<TransactionPage> QueryAsync(TransactionQuery q);
    Task<Transaction?> TransactionAsync(Guid id);
    Task<IReadOnlyList<Transaction>> TransferGroupAsync(Guid groupId);
    /// <summary>Inserts one or more transactions atomically (e.g. both legs of a transfer) with audit entries.</summary>
    Task InsertAsync(IReadOnlyList<Transaction> txs, string auditSummary, string auditAction = "create");
    /// <summary>Replaces transactions (header, splits, tags) atomically with audit entries.</summary>
    Task ReplaceAsync(IReadOnlyList<Transaction> txs, string auditSummary);
    Task SoftDeleteAsync(IReadOnlyList<Guid> ids, string auditSummary);
    Task RestoreAsync(IReadOnlyList<Guid> ids, string auditSummary);
    Task<int> SetCategoryAsync(IReadOnlyList<Guid> transactionIds, Guid? categoryId, ProfileScope scope);

    // Aggregates
    Task<IReadOnlyList<FlowLine>> FlowLinesAsync(ProfileScope scope, DateOnly from, DateOnly to, IReadOnlyList<Guid>? accountIds = null);
    Task<IReadOnlyList<(int Year, int Month, FlowLine Line)>> MonthlyFlowLinesAsync(ProfileScope scope, DateOnly from, DateOnly to);
    Task<IReadOnlyList<CategoryUsage>> SpendingByCategoryAsync(ProfileScope scope, DateOnly from, DateOnly to, bool personalOnly);
    /// <summary>Income by category: standard splits in income categories plus uncategorised inflows (Guid.Empty).</summary>
    Task<IReadOnlyList<CategoryUsage>> IncomeByCategoryAsync(ProfileScope scope, DateOnly from, DateOnly to);
    Task<IReadOnlyList<(string Payee, decimal Amount, int Count)>> TopPayeesAsync(ProfileScope scope, DateOnly from, DateOnly to, int limit);
    Task<IReadOnlyList<Suggestions.History>> PayeeHistoryAsync(ProfileScope scope, int limit);
    Task<IReadOnlyList<(DateOnly Date, decimal Balance)>> BalanceHistoryAsync(Guid accountId, DateOnly from, DateOnly to);

    // Reimbursements
    Task<IReadOnlyList<ReceivableSplit>> ReceivablesAsync(ProfileScope scope);
    Task<IReadOnlyList<ReimbursementAllocation>> AllocationsAsync(ProfileScope scope);
    Task InsertReimbursementAsync(Transaction tx, IReadOnlyList<ReimbursementAllocation> allocations);
    Task SetReimbursementStatusAsync(Guid splitId, ReimbursementStatus status);

    // Audit
    Task<IReadOnlyList<AuditEntry>> AuditAsync(string? entityId, int limit);
    Task AppendAuditAsync(Guid? profileId, string entityType, string entityId, string action, string summary, string? before = null, string? after = null);
}
