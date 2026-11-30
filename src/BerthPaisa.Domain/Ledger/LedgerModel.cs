// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.Domain.Ledger;

public enum ProfileKind { Self, Partner, Dependent, Household, Other }

public enum AccountType
{
    Checking, Savings, Cash, CreditCard, Mortgage, AutoLoan, PersonalLoan, StudentLoan, OtherLoan,
    Investment, Retirement, OtherAsset, OtherLiability,
}

public enum AccountClass { Asset, Liability }

public enum TransactionKind
{
    /// <summary>Income, expense or refund. Classified by its split categories.</summary>
    Standard,
    /// <summary>One leg of a movement between two of the user's accounts. Never income or spending.</summary>
    Transfer,
    /// <summary>Money received back for someone else's share of an earlier expense. Not income by default.</summary>
    Reimbursement,
    /// <summary>Balance correction or opening entry. Never income or spending.</summary>
    Adjustment,
}

public enum CategoryKind { Expense, Income }

public enum SplitOwner { Self, Other }

public enum ReimbursementStatus { None, Expected, Requested, Settled, Forgiven }

public enum TransactionStatus { Cleared, Pending }

public static class AccountTypes
{
    public static AccountClass ClassOf(this AccountType t) => t switch
    {
        AccountType.CreditCard or AccountType.Mortgage or AccountType.AutoLoan or AccountType.PersonalLoan
            or AccountType.StudentLoan or AccountType.OtherLoan or AccountType.OtherLiability => AccountClass.Liability,
        _ => AccountClass.Asset,
    };

    public static bool IsLoan(this AccountType t) =>
        t is AccountType.Mortgage or AccountType.AutoLoan or AccountType.PersonalLoan or AccountType.StudentLoan or AccountType.OtherLoan;

    public static bool IsInvestment(this AccountType t) => t is AccountType.Investment or AccountType.Retirement;

    /// <summary>Accounts whose balance is spendable cash (used by safe-to-spend and cash-flow forecasts).</summary>
    public static bool IsLiquid(this AccountType t) => t is AccountType.Checking or AccountType.Savings or AccountType.Cash;

    public static string DisplayName(this AccountType t) => t switch
    {
        AccountType.CreditCard => "Credit card",
        AccountType.AutoLoan => "Auto loan",
        AccountType.PersonalLoan => "Personal loan",
        AccountType.StudentLoan => "Student loan",
        AccountType.OtherLoan => "Other loan",
        AccountType.OtherAsset => "Other asset",
        AccountType.OtherLiability => "Other liability",
        AccountType.Retirement => "Retirement",
        _ => t.ToString(),
    };
}

public sealed record Profile(Guid Id, string Name, ProfileKind Kind, string Color, bool IsPrimary, int SortOrder = 0, bool IsArchived = false);

public sealed record Account(
    Guid Id,
    Guid ProfileId,
    string Name,
    AccountType Type,
    string? Institution,
    string? Last4,
    string Currency,
    decimal OpeningBalance,
    DateOnly OpeningDate,
    decimal? CreditLimit = null,
    bool IncludeInNetWorth = true,
    bool IncludeInSafeToSpend = true,
    bool IsArchived = false,
    string? Notes = null,
    int SortOrder = 0)
{
    public AccountClass Class => Type.ClassOf();
}

/// <param name="TaxTag">Tax-summary line this category counts toward (see <see cref="TaxTags"/>); null when not tax-related.</param>
public sealed record Category(Guid Id, Guid ProfileId, Guid? ParentId, string Name, CategoryKind Kind, bool IsEssential, string? Color = null, bool IsArchived = false, string? TaxTag = null);

/// <summary>Tax-summary lines. Totals are records of what was entered, not tax advice or a filing.</summary>
public static class TaxTags
{
    public const string Charity = "charity";
    public const string Medical = "medical";
    public const string MortgageInterest = "mortgage-interest";
    public const string PropertyTax = "property-tax";
    public const string StateLocalTax = "state-local-tax";
    public const string Education = "education";
    public const string Childcare = "childcare";
    public const string Business = "business";
    public const string TaxPaid = "tax-paid";

    public static readonly IReadOnlyList<(string Tag, string Name)> All =
    [
        (Charity, "Charitable donations"),
        (Medical, "Medical & dental"),
        (MortgageInterest, "Mortgage interest"),
        (PropertyTax, "Property tax"),
        (StateLocalTax, "State & local income tax"),
        (Education, "Education"),
        (Childcare, "Childcare"),
        (Business, "Business expenses"),
        (TaxPaid, "Taxes paid (estimated payments, balance due)"),
    ];

    public static bool IsKnown(string? tag) => tag is null || All.Any(t => t.Tag == tag);
    public static string NameOf(string tag) => All.FirstOrDefault(t => t.Tag == tag).Name ?? tag;
}

public sealed record Counterparty(Guid Id, Guid ProfileId, string Name, Guid? LinkedProfileId = null);

public sealed record Split(
    Guid Id,
    Guid? CategoryId,
    decimal Amount,
    string? Memo = null,
    SplitOwner Owner = SplitOwner.Self,
    Guid? CounterpartyId = null,
    ReimbursementStatus Reimbursement = ReimbursementStatus.None);

public sealed record Transaction(
    Guid Id,
    Guid ProfileId,
    Guid AccountId,
    DateOnly Date,
    decimal Amount,
    string Currency,
    string? Payee,
    string? Memo,
    TransactionKind Kind,
    TransactionStatus Status,
    IReadOnlyList<Split> Splits,
    Guid? TransferGroupId = null,
    Guid? CounterpartyId = null,
    Guid? ImportBatchId = null,
    IReadOnlyList<string>? Tags = null,
    decimal? OriginalAmount = null,
    string? OriginalCurrency = null,
    decimal? FxRate = null,
    DateOnly? FxDate = null);
