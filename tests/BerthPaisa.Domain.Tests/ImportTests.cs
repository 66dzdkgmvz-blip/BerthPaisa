// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Domain.Tests;

public class ImportPlannerTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Dictionary<string, Guid> NoCategories = new(StringComparer.OrdinalIgnoreCase);

    private static RawTable Table(params string[][] rows) => new(["Date", "Description", "Amount"], rows.Select(r => (IReadOnlyList<string>)r).ToList());

    private static ImportMapping Signed(string format = "yyyy-MM-dd") => new(0, AmountMode.Signed, 2, null, null, 1, null, null, format);

    [Theory]
    [InlineData("$1,234.56", 1234.56)]
    [InlineData("-12.30", -12.30)]
    [InlineData("(12.30)", -12.30)]
    [InlineData("12.30-", -12.30)]
    [InlineData("+5", 5)]
    [InlineData(" 7.5 ", 7.5)]
    [InlineData("1 000.00", 1000)]
    public void Amounts_in_common_bank_formats_parse(string text, double expected)
    {
        Assert.True(ImportPlanner.TryParseAmount(text, out var v));
        Assert.Equal((decimal)expected, v);
    }

    [Theory]
    [InlineData("12,30.5.1")]
    [InlineData("abc")]
    [InlineData("1e5")]
    [InlineData("")]
    [InlineData("=1+2")]
    public void Non_amounts_are_rejected(string text) => Assert.False(ImportPlanner.TryParseAmount(text, out _));

    [Fact]
    public void Ambiguous_dates_offer_both_us_and_day_first_formats()
    {
        var formats = ImportPlanner.CandidateDateFormats(["03/04/2026", "05/06/2026"]);
        Assert.Contains("MM/dd/yyyy", formats);
        Assert.Contains("dd/MM/yyyy", formats);
        Assert.Equal(["M/d/yyyy", "MM/dd/yyyy"], ImportPlanner.CandidateDateFormats(["03/04/2026", "12/31/2026"]).Where(f => f.Contains('/')).Take(2));
        Assert.DoesNotContain("MM/dd/yyyy", ImportPlanner.CandidateDateFormats(["31/12/2026"]));
        // One unreadable value doesn't prevent detection; that row becomes an error instead.
        Assert.Contains("MM/dd/yyyy", ImportPlanner.CandidateDateFormats(["10/15/2026", "bad date", "10/16/2026"]));
        Assert.Empty(ImportPlanner.CandidateDateFormats(["nope", "never"]));
    }

    [Fact]
    public void Header_guessing_maps_debit_and_credit_columns()
    {
        var t = new RawTable(["Posted Date", "Payee", "Debit", "Credit", "Memo"], [["2026-01-02", "Coffee", "4.50", "", "card"]]);
        var m = ImportPlanner.GuessMapping(t);
        Assert.Equal(AmountMode.DebitCredit, m.AmountMode);
        Assert.Equal((0, 2, 3, 1, 4), (m.DateColumn, m.DebitColumn!.Value, m.CreditColumn!.Value, m.PayeeColumn!.Value, m.MemoColumn!.Value));
        var plan = ImportPlanner.Build(t, m, Account, [], NoCategories);
        Assert.Equal(-4.50m, Assert.Single(plan.Rows).Amount);
    }

    [Fact]
    public void Invalid_rows_are_reported_with_reasons_and_never_included()
    {
        var plan = ImportPlanner.Build(Table(
            ["2026-01-05", "Groceries", "-82.15"],
            ["not a date", "Bad", "-1"],
            ["2026-01-06", "Zero", "0"],
            ["2026-01-07", "Too precise", "-1.005"],
            ["2026-01-08", "", ""],
            ["", "", ""]), Signed(), Account, [], NoCategories);
        Assert.Equal(5, plan.Rows.Count);                      // the fully blank row is skipped
        Assert.Equal(1, plan.Ready);
        Assert.Equal(4, plan.Errors);
        Assert.Contains("not a date", plan.Rows[1].Message);
        Assert.Contains("zero", plan.Rows[2].Message);
        Assert.Contains("two decimal places", plan.Rows[3].Message);
        Assert.Contains("Missing amount", plan.Rows[4].Message);
        Assert.All(plan.Rows.Where(r => r.Status == ImportRowStatus.Error), r => Assert.False(r.Include));
        Assert.Single(plan.Included);
        Assert.Equal(3, plan.Rows[1].RowNumber);                // spreadsheet row numbers (header is row 1)
    }

    [Fact]
    public void Reimporting_an_overlapping_statement_skips_exactly_the_rows_already_present()
    {
        // The account already has one coffee on Jan 3 and the grocery run; the file has two coffees on Jan 3.
        var existing = new List<ExistingRow> { new(new(2026, 1, 3), -4.50m, "COFFEE SHOP #12"), new(new(2026, 1, 5), -82.15m, "Groceries") };
        var plan = ImportPlanner.Build(Table(
            ["2026-01-03", "Coffee Shop #12", "-4.50"],
            ["2026-01-03", "Coffee Shop #12", "-4.50"],
            ["2026-01-05", "Groceries", "-82.15"],
            ["2026-01-09", "Rent", "-1500"]), Signed(), Account, existing, NoCategories);
        Assert.Equal(ImportRowStatus.Duplicate, plan.Rows[0].Status);
        Assert.False(plan.Rows[0].Include);
        // The second identical coffee is not in the account yet: the one existing coffee was matched by the first row.
        Assert.Equal(ImportRowStatus.Ready, plan.Rows[1].Status);
        Assert.True(plan.Rows[1].Include);
        Assert.Equal(ImportRowStatus.Duplicate, plan.Rows[2].Status);
        Assert.Equal(ImportRowStatus.Ready, plan.Rows[3].Status);
        Assert.Equal(2, plan.Duplicates);
        Assert.Equal(2, plan.Included.Count);

        // Importing the same file again after that finds every row present.
        var after = existing.Concat([new ExistingRow(new(2026, 1, 3), -4.50m, "Coffee Shop #12"), new ExistingRow(new(2026, 1, 9), -1500m, "Rent")]).ToList();
        var again = ImportPlanner.Build(Table(
            ["2026-01-03", "Coffee Shop #12", "-4.50"],
            ["2026-01-03", "Coffee Shop #12", "-4.50"],
            ["2026-01-05", "Groceries", "-82.15"],
            ["2026-01-09", "Rent", "-1500"]), Signed(), Account, after, NoCategories);
        Assert.Equal(4, again.Duplicates);
        Assert.Empty(again.Included);
    }

    [Fact]
    public void Similar_existing_records_are_possible_duplicates_and_excluded_by_default()
    {
        var existing = new List<ExistingRow> { new(new(2026, 2, 1), -45.00m, "Electric Co") };
        var plan = ImportPlanner.Build(Table(["2026-02-03", "ELECTRIC CO ONLINE PMT", "-45.00"]), Signed(), Account, existing, NoCategories);
        var row = Assert.Single(plan.Rows);
        Assert.Equal(ImportRowStatus.PossibleDuplicate, row.Status);
        Assert.False(row.Include);
        Assert.Contains("2026-02-01", row.Message);
    }

    [Fact]
    public void Repeated_rows_within_one_file_are_flagged_but_included()
    {
        var plan = ImportPlanner.Build(Table(["2026-03-01", "Parking", "-2.00"], ["2026-03-01", "Parking", "-2.00"]), Signed(), Account, [], NoCategories);
        Assert.Equal(ImportRowStatus.Ready, plan.Rows[0].Status);
        Assert.Equal(ImportRowStatus.PossibleDuplicate, plan.Rows[1].Status);
        Assert.True(plan.Rows[1].Include);
        Assert.Contains("row 2", plan.Rows[1].Message);
        Assert.Equal(2, plan.Included.Count);
    }

    [Fact]
    public void Inverted_sign_and_category_matching()
    {
        var cat = Guid.NewGuid();
        var t = new RawTable(["Date", "Description", "Amount", "Category"], [["01/15/2026", "Gas", "40.00", "fuel"], ["01/16/2026", "Refund", "-10.00", "Nope"]]);
        var m = new ImportMapping(0, AmountMode.SignedInverted, 2, null, null, 1, null, 3, "MM/dd/yyyy");
        var plan = ImportPlanner.Build(t, m, Account, [], new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { ["Fuel"] = cat });
        Assert.Equal(-40.00m, plan.Rows[0].Amount);            // a positive card charge is money out
        Assert.Equal(cat, plan.Rows[0].CategoryId);
        Assert.Equal(10.00m, plan.Rows[1].Amount);
        Assert.Null(plan.Rows[1].CategoryId);
        Assert.Contains("not found", plan.Rows[1].Message);
        Assert.Equal(ImportRowStatus.Ready, plan.Rows[1].Status);
        Assert.Equal(new DateOnly(2026, 1, 15), plan.Rows[0].Date);
    }

    [Fact]
    public void Fingerprints_match_the_ledger_duplicate_rules()
    {
        var plan = ImportPlanner.Build(Table(["2026-04-01", "Book Store 0042", "-19.99"]), Signed(), Account, [], NoCategories);
        Assert.Equal(DuplicateDetection.Fingerprint(Account, new(2026, 4, 1), -19.99m, "BOOK STORE"), plan.Rows[0].Fingerprint);
    }
}
