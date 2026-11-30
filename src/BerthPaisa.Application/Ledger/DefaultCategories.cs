// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Application.Ledger;

/// <summary>A sensible starting set of U.S. household categories. Fully editable after creation.</summary>
public static class DefaultCategories
{
    private static readonly (string Name, CategoryKind Kind, bool Essential, string[] Children)[] Seed =
    [
        ("Salary & wages", CategoryKind.Income, false, []),
        ("Bonus", CategoryKind.Income, false, []),
        ("Side income", CategoryKind.Income, false, []),
        ("Interest earned", CategoryKind.Income, false, []),
        ("Gifts received", CategoryKind.Income, false, []),
        ("Other income", CategoryKind.Income, false, []),

        ("Housing", CategoryKind.Expense, true, ["Rent", "Mortgage interest", "Property tax", "Home insurance", "Maintenance"]),
        ("Utilities", CategoryKind.Expense, true, ["Electricity", "Gas & heating", "Water & trash", "Phone", "Internet"]),
        ("Groceries", CategoryKind.Expense, true, []),
        ("Transportation", CategoryKind.Expense, true, ["Fuel", "Public transit", "Parking & tolls", "Auto insurance", "Car maintenance", "Rideshare"]),
        ("Health", CategoryKind.Expense, true, ["Health insurance", "Medical", "Pharmacy", "Dental & vision"]),
        ("Childcare & education", CategoryKind.Expense, true, ["Tuition", "Books & supplies", "Childcare"]),
        ("Debt interest & fees", CategoryKind.Expense, true, ["Card interest", "Loan interest", "Bank fees"]),
        ("Taxes", CategoryKind.Expense, true, []),
        ("Dining out", CategoryKind.Expense, false, ["Restaurants", "Coffee", "Delivery"]),
        ("Shopping", CategoryKind.Expense, false, ["Clothing", "Electronics", "Household"]),
        ("Entertainment", CategoryKind.Expense, false, ["Streaming", "Events", "Hobbies"]),
        ("Subscriptions", CategoryKind.Expense, false, []),
        ("Travel", CategoryKind.Expense, false, ["Flights", "Lodging"]),
        ("Personal care", CategoryKind.Expense, false, []),
        ("Fitness", CategoryKind.Expense, false, []),
        ("Gifts & donations", CategoryKind.Expense, false, []),
        ("Pets", CategoryKind.Expense, false, []),
        ("Other expenses", CategoryKind.Expense, false, []),
    ];

    /// <summary>Default tax-summary lines; the same mapping is applied to existing workspaces by migration 0006.</summary>
    private static readonly Dictionary<string, string> Tax = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Mortgage interest"] = TaxTags.MortgageInterest,
        ["Property tax"] = TaxTags.PropertyTax,
        ["Medical"] = TaxTags.Medical,
        ["Pharmacy"] = TaxTags.Medical,
        ["Dental & vision"] = TaxTags.Medical,
        ["Health insurance"] = TaxTags.Medical,
        ["Gifts & donations"] = TaxTags.Charity,
        ["Tuition"] = TaxTags.Education,
        ["Books & supplies"] = TaxTags.Education,
        ["Childcare"] = TaxTags.Childcare,
        ["Taxes"] = TaxTags.TaxPaid,
    };

    public static IEnumerable<Category> For(Guid profileId)
    {
        foreach (var (name, kind, essential, children) in Seed)
        {
            var parent = new Category(Guid.CreateVersion7(), profileId, null, name, kind, essential, TaxTag: Tax.GetValueOrDefault(name));
            yield return parent;
            foreach (var child in children)
                yield return new Category(Guid.CreateVersion7(), profileId, parent.Id, child, kind, essential, TaxTag: Tax.GetValueOrDefault(child));
        }
    }
}
