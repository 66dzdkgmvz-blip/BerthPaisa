// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.App.ViewModels.Transactions;

public sealed record AccountOption(Guid? Id, string Name, string Caption, Guid? ProfileId, AccountType? Type)
{
    public static readonly AccountOption AllAccounts = new(null, "All accounts", "", null, null);
    public override string ToString() => Name;
}

public sealed record CategoryOption(Guid? Id, string Name, string Group, CategoryKind? Kind, bool IsChild)
{
    public static readonly CategoryOption None = new(null, "Uncategorized", "", null, false);
    public string Indented => IsChild ? "    " + Name : Name;
    public override string ToString() => Name;

    public static IReadOnlyList<CategoryOption> Build(IEnumerable<Category> categories, bool includeNone = true)
    {
        var list = new List<CategoryOption>();
        if (includeNone) list.Add(None);
        var all = categories.Where(c => !c.IsArchived).ToList();
        foreach (var kind in new[] { CategoryKind.Expense, CategoryKind.Income })
        {
            foreach (var parent in all.Where(c => c.ParentId is null && c.Kind == kind).OrderBy(c => c.Name))
            {
                list.Add(new CategoryOption(parent.Id, parent.Name, kind == CategoryKind.Expense ? "Spending" : "Income", kind, false));
                foreach (var child in all.Where(c => c.ParentId == parent.Id).OrderBy(c => c.Name))
                    list.Add(new CategoryOption(child.Id, $"{parent.Name} › {child.Name}", kind == CategoryKind.Expense ? "Spending" : "Income", kind, true));
            }
        }
        return list;
    }
}

public sealed record PeriodOption(string Key, string Name)
{
    public static readonly PeriodOption[] All =
    [
        new("this-month", "This month"), new("last-month", "Last month"), new("90", "Last 90 days"),
        new("ytd", "This year"), new("last-year", "Last year"), new("all", "All time"),
    ];

    public (DateOnly? From, DateOnly? To) Range(DateOnly today) => Key switch
    {
        "this-month" => (new DateOnly(today.Year, today.Month, 1), new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1)),
        "last-month" => (new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1).AddDays(-1)),
        "90" => (today.AddDays(-89), today),
        "ytd" => (new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31)),
        "last-year" => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
        _ => (null, null),
    };
}

public sealed record KindFilterOption(string Key, string Name)
{
    public static readonly KindFilterOption[] All =
    [
        new("all", "All types"), new("spending", "Spending & income"), new("transfer", "Transfers"),
        new("shared", "Shared with others"), new("uncategorized", "Uncategorized"), new("reimbursement", "Reimbursements"),
    ];
}
