// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Import;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Export;
using BerthPaisa.Infrastructure.Import;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Tests.Ledger;
using PdfSharp.Drawing;

namespace BerthPaisa.Infrastructure.Tests.Data;

/// <summary>
/// Card statements are generated as real text PDFs (PDFsharp) in each bank's layout with fictional, reconciling numbers,
/// then read back through PdfPig, so text extraction, layout parsing and the totals check are all exercised together.
/// </summary>
public class StatementImportTests
{
    private record Item(double X, string Text);
    private record Row(double Y, params Item[] Items);

    private static Row R(double y, params (double X, string T)[] items) => new(y, items.Select(i => new Item(i.X, i.T)).ToArray());
    /// <summary>A line of plain text at x = 40.</summary>
    private static Row T(double y, string text) => R(y, (40, text));

    private static byte[] Pdf(params Row[][] pages)
    {
        ReportExporter.EnsureFonts();
        using var doc = new PdfSharp.Pdf.PdfDocument();
        var font = new XFont("Arial", 8);
        foreach (var rows in pages)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(612);
            page.Height = XUnit.FromPoint(792);
            using var g = XGraphics.FromPdfPage(page);
            foreach (var r in rows)
                foreach (var i in r.Items) g.DrawString(i.Text, font, XBrushes.Black, i.X, r.Y);
        }
        using var ms = new MemoryStream();
        doc.Save(ms);
        return ms.ToArray();
    }

    // Legacy Chase business layout (as in the user's sample): separate Credit and Debit columns, reference numbers, two pages,
    // December/January crossing, and a finance-charge table afterwards that must not be read as transactions or totals.
    private static byte[] ChaseLegacy() => Pdf(
    [
        T(40, "CHASE Statement for account number: 4427 xxxx xxxx 8871"),
        T(60, "Opening/Closing Date: 12/20/25 - 01/18/26"),
        R(90, (40, "Previous Balance"), (200, "$1,000.00"), (300, "Total Credit Line"), (420, "$13,020")),
        R(102, (40, "Payment, Credits"), (200, "-$600.00"), (300, "Available Credit"), (420, "$12,338")),
        R(114, (40, "Purchases, Cash, Debits"), (200, "+$350.50")),
        R(126, (40, "New Balance"), (200, "$750.50")),
        T(160, "TRANSACTIONS"),
        R(172, (40, "Date"), (70, "Reference Number"), (200, "Merchant Name or Transaction Description"), (450, "Credit"), (520, "Debit")),
        R(184, (40, "12/22"), (70, "2475180771310002"), (200, "HARDWARE STORE CHICAGO IL"), (520, "120.25")),
        R(196, (40, "12/28"), (70, "2475180771310003"), (200, "GROCERY MART CHICAGO IL"), (520, "80.00")),
        R(208, (40, "01/05"), (70, "7400180771310004"), (200, "Payment Thank You"), (450, "590.00")),
    ],
    [
        T(40, "Opening/Closing Date: 12/20/25 - 01/18/26"),
        T(70, "TRANSACTIONS"),
        R(82, (40, "Date"), (70, "Reference Number"), (200, "Merchant Name or Transaction Description"), (450, "Credit"), (520, "Debit")),
        R(94, (40, "01/07"), (70, "2475180771310005"), (200, "BOOK SHOP CHICAGO IL"), (520, "100.00")),
        R(106, (40, "01/10"), (70, "2475180771310006"), (200, "REFUND OUTLET STORE"), (450, "10.00")),
        R(118, (40, "01/15"), (70, "2475180771310007"), (200, "CORNER COFFEE CHICAGO IL"), (520, "50.25")),
        T(160, "FINANCE CHARGES"),
        R(172, (40, "Purchases"), (120, "V .04107%"), (200, "14.99%"), (260, "$25.00"), (330, "$0.00")),
    ]);

    private static Row[] ChaseModernPage(bool dropOne) =>
    [
        T(40, "chase.com Account Number: XXXX XXXX XXXX 1234"),
        T(60, "Opening/Closing Date 12/20/25 - 01/19/26"),
        R(90, (40, "Previous Balance"), (200, "$500.00")),
        R(102, (40, "Payment, Credits"), (200, "-$500.00")),
        R(114, (40, "Purchases"), (200, "+$245.30")),
        R(126, (40, "Cash Advances"), (200, "$0.00")),
        R(138, (40, "Balance Transfers"), (200, "$0.00")),
        R(150, (40, "Fees Charged"), (200, "$0.00")),
        R(162, (40, "Interest Charged"), (200, "+$4.70")),
        R(174, (40, "New Balance"), (200, "$250.00")),
        T(210, "ACCOUNT ACTIVITY"),
        R(222, (40, "Date of Transaction"), (150, "Merchant Name or Transaction Description"), (500, "$ Amount")),
        T(234, "PAYMENTS AND OTHER CREDITS"),
        R(246, (40, "01/02"), (150, "Payment Thank You-Mobile"), (500, "-500.00")),
        T(258, "PURCHASE"),
        R(270, (40, "12/21"), (150, "AMAZON MKTPL*AB12 Amzn.com/bill WA"), (500, "45.30")),
        .. dropOne ? Array.Empty<Row>() : [R(282, (40, "12/30"), (150, "TRADER JOE'S #123 CHICAGO IL"), (500, "120.00"))],
        R(294, (40, "01/10"), (150, "SHELL OIL 5744 CHICAGO IL"), (500, "80.00")),
        T(306, "INTEREST CHARGED"),
        R(318, (40, "01/19"), (150, "PURCHASE INTEREST CHARGE"), (500, "4.70")),
        R(330, (40, "TOTAL INTEREST FOR THIS PERIOD"), (500, "$4.70")),
        T(350, "2026 Totals Year-to-Date"),
        T(370, "INTEREST CHARGES"),
        R(382, (40, "Purchases"), (150, "24.99%(v)(d)"), (300, "$500.00"), (400, "$4.70")),
    ];

    private static ParsedStatement Parse(byte[] pdf) => PdfStatementReader.Parse(pdf);

    [Fact]
    public void Chase_legacy_two_column_layout_reconciles_and_resolves_years()
    {
        var s = Parse(ChaseLegacy());
        Assert.Equal("Chase", s.Issuer);
        Assert.True(s.Verified, string.Join(" | ", s.Problems.Concat(s.Checks.Select(c => $"{c.Name} {c.Expected}/{c.Found}"))));
        Assert.Equal("8871", s.Last4);
        Assert.Equal((new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 18)), (s.PeriodStart!.Value, s.PeriodEnd));
        Assert.Equal(6, s.Transactions.Count);
        var hw = s.Transactions[0];
        Assert.Equal((new DateOnly(2025, 12, 22), "HARDWARE STORE CHICAGO IL", -120.25m), (hw.Date, hw.Description, hw.Amount));   // reference number stripped
        Assert.Equal(590.00m, s.Transactions.Single(t => t.Description == "Payment Thank You").Amount);
        Assert.Equal(new DateOnly(2026, 1, 15), s.Transactions[^1].Date);
        Assert.Equal((350.50m, 600.00m), (s.Charges, s.Credits));
    }

    [Fact]
    public void Chase_current_signed_layout_reconciles_including_interest()
    {
        var s = Parse(Pdf(ChaseModernPage(dropOne: false)));
        Assert.True(s.Verified, string.Join(" | ", s.Problems.Concat(s.Checks.Select(c => $"{c.Name} {c.Expected}/{c.Found}"))));
        Assert.Equal("1234", s.Last4);
        Assert.Equal(5, s.Transactions.Count);
        Assert.Contains(s.Transactions, t => t.Description == "PURCHASE INTEREST CHARGE" && t.Amount == -4.70m);
        Assert.Equal(500m, s.Transactions.Single(t => t.Amount > 0).Amount);
        Assert.Equal(new DateOnly(2025, 12, 21), s.Transactions.Single(t => t.Description.StartsWith("AMAZON", StringComparison.Ordinal)).Date);
    }

    [Fact]
    public void A_statement_whose_transactions_do_not_match_its_totals_is_not_verified()
    {
        var s = Parse(Pdf(ChaseModernPage(dropOne: true)));
        Assert.False(s.Verified);
        var c = s.Checks.Single(x => !x.Ok);
        Assert.Equal(("Purchases, fees and interest", 250.00m, 130.00m), (c.Name, c.Expected, c.Found));
    }

    [Fact]
    public void American_express_layout_with_wrapped_lines_and_undated_interest()
    {
        var s = Parse(Pdf(
        [
            T(40, "American Express Account Ending 1-23456"),
            T(60, "Closing Date 01/18/26"),
            R(90, (40, "Previous Balance"), (200, "$300.00")),
            R(102, (40, "Payments/Credits"), (200, "-$300.00")),
            R(114, (40, "New Charges"), (200, "+$150.00")),
            R(126, (40, "Fees"), (200, "+$0.00")),
            R(138, (40, "Interest Charged"), (200, "+$3.21")),
            R(150, (40, "New Balance"), (200, "=$153.21")),
            T(190, "Detail"),
            T(202, "Payments"),
            R(214, (40, "01/05/26*"), (110, "ONLINE PAYMENT - THANK YOU"), (500, "-$300.00")),
            T(226, "New Charges"),
            R(238, (40, "12/27/25"), (110, "UBER TRIP HELP.UBER.COM CA"), (500, "$25.50")),
            R(250, (40, "01/03/26"), (110, "WHOLE FOODS MARKET"), (500, "$124.50")),
            R(260, (110, "AUSTIN TX")),
            T(272, "Interest Charged"),
            R(284, (40, "Interest Charge on Pay Over Time Purchases"), (500, "$3.21")),
            R(296, (40, "Total Interest Charged for this Period"), (500, "$3.21")),
            T(320, "Interest Charge Calculation"),
            R(332, (40, "Pay Over Time"), (200, "19.99%"), (300, "$400.00"), (400, "$3.21")),
        ]));
        Assert.Equal("American Express", s.Issuer);
        Assert.True(s.Verified, string.Join(" | ", s.Problems.Concat(s.Checks.Select(c => $"{c.Name} {c.Expected}/{c.Found}"))));
        Assert.Equal("WHOLE FOODS MARKET AUSTIN TX", s.Transactions.Single(t => t.Amount == -124.50m).Description);
        Assert.Equal(new DateOnly(2026, 1, 18), s.Transactions.Single(t => t.Amount == -3.21m).Date);   // posted at closing
        Assert.Equal(new DateOnly(2025, 12, 27), s.Transactions.Single(t => t.Amount == -25.50m).Date);
    }

    [Fact]
    public void Us_bank_layout_uses_transaction_date_and_cr_notation()
    {
        var s = Parse(Pdf(
        [
            T(40, "U.S. Bank Account: 4147 98** **** 5512"),
            R(60, (40, "Open Date: 12/20/2025"), (250, "Closing Date: 01/18/2026")),
            R(90, (40, "Previous Balance"), (200, "$1,200.00")),
            R(102, (40, "Payments"), (190, "-"), (200, "$1,200.00")),
            R(114, (40, "Other Credits"), (190, "-"), (200, "$15.00")),
            R(126, (40, "Purchases"), (190, "+"), (200, "$400.00")),
            R(138, (40, "Balance Transfers"), (190, "+"), (200, "$0.00")),
            R(150, (40, "Advances"), (190, "+"), (200, "$0.00")),
            R(162, (40, "Fees Charged"), (190, "+"), (200, "$0.00")),
            R(174, (40, "Interest Charged"), (190, "+"), (200, "$0.00")),
            R(186, (40, "New Balance"), (190, "="), (200, "$385.00")),
            T(220, "Transactions"),
            R(232, (40, "Post Date"), (90, "Trans Date"), (140, "Ref #"), (190, "Transaction Description"), (500, "Amount")),
            T(244, "Payments and Other Credits"),
            R(256, (40, "01/06"), (90, "01/06"), (140, "8401"), (190, "PAYMENT THANK YOU"), (480, "$1,200.00"), (530, "CR")),
            R(268, (40, "01/09"), (90, "01/08"), (140, "2210"), (190, "RETURN TARGET"), (480, "$15.00"), (530, "CR")),
            T(280, "Purchases and Other Debits"),
            R(292, (40, "12/22"), (90, "12/21"), (140, "5531"), (190, "COSTCO WHSE #388"), (480, "$250.00")),
            R(304, (40, "01/12"), (90, "01/11"), (140, "7702"), (190, "NETFLIX.COM"), (480, "$150.00")),
            R(316, (40, "Total This Period"), (480, "$400.00")),
            T(340, "Interest Charge Calculation"),
        ]));
        Assert.Equal("U.S. Bank", s.Issuer);
        Assert.True(s.Verified, string.Join(" | ", s.Problems.Concat(s.Checks.Select(c => $"{c.Name} {c.Expected}/{c.Found}"))));
        Assert.Equal("5512", s.Last4);
        Assert.True(s.Transactions.Any(t => t.Description == "COSTCO WHSE #388"), string.Join(" | ", s.Transactions.Select(t => $"{t.Date} [{t.Description}] {t.Amount}")));
        Assert.Equal(new DateOnly(2025, 12, 21), s.Transactions.Single(t => t.Description == "COSTCO WHSE #388").Date);   // trans date, not post date
        Assert.True(s.Transactions.Count(t => t.Description == "PAYMENT THANK YOU") == 1, string.Join(" | ", s.Transactions.Select(t => $"{t.Date} [{t.Description}] {t.Amount}")));
        Assert.Equal(1200m, s.Transactions.Single(t => t.Description == "PAYMENT THANK YOU").Amount);
    }

    [Fact]
    public void Wells_fargo_credits_and_charges_columns()
    {
        var s = Parse(Pdf(
        [
            T(40, "Wells Fargo Account Number Ending in 9876"),
            T(60, "Statement Period 12/20/2025 to 01/18/2026"),
            R(90, (40, "Previous Balance"), (300, "$800.00")),
            R(102, (40, "- Payments"), (300, "$800.00")),
            R(114, (40, "- Other Credits"), (300, "$0.00")),
            R(126, (40, "+ Cash Advances"), (300, "$0.00")),
            R(138, (40, "+ Purchases, Balance Transfers & Other Charges"), (300, "$210.00")),
            R(150, (40, "+ Fees Charged"), (300, "$0.00")),
            R(162, (40, "+ Interest Charged"), (300, "$0.00")),
            R(174, (40, "= New Balance"), (300, "$210.00")),
            T(210, "Transactions"),
            R(222, (40, "Trans Date"), (90, "Post Date"), (140, "Reference Number"), (250, "Description"), (450, "Credits"), (520, "Charges")),
            R(234, (40, "12/24"), (90, "12/26"), (140, "8500239485AB"), (250, "AMAZON.COM SEATTLE WA"), (520, "90.00")),
            R(246, (40, "01/03"), (90, "01/04"), (140, "1234567890CD"), (250, "PAYMENT RECEIVED"), (450, "800.00")),
            R(258, (40, "01/10"), (90, "01/11"), (140, "9876543210EF"), (250, "WHOLE FOODS"), (520, "120.00")),
            T(290, "Interest Charge Calculation"),
        ]));
        Assert.Equal("Wells Fargo", s.Issuer);
        Assert.True(s.Verified, string.Join(" | ", s.Problems.Concat(s.Checks.Select(c => $"{c.Name} {c.Expected}/{c.Found}"))));
        Assert.Equal("9876", s.Last4);
        Assert.Equal(("AMAZON.COM SEATTLE WA", -90m, new DateOnly(2025, 12, 24)), (s.Transactions[0].Description, s.Transactions[0].Amount, s.Transactions[0].Date));
    }

    [Fact]
    public void Cardless_layout_reconciles()
    {
        var s = Parse(Pdf(
        [
            T(40, "Cardless Card ending in 4321"),
            T(60, "Statement period 12/20/2025 - 01/18/2026"),
            R(90, (40, "Previous balance"), (200, "$100.00")),
            R(102, (40, "Payments"), (200, "-$100.00")),
            R(114, (40, "Purchases"), (200, "$64.10")),
            R(126, (40, "Interest Charged"), (200, "$0.00")),
            R(138, (40, "New balance"), (200, "$64.10")),
            T(170, "Transactions"),
            R(182, (40, "Date"), (100, "Description"), (500, "Amount")),
            R(194, (40, "12/29"), (100, "CHIPOTLE 1234"), (500, "$14.10")),
            R(206, (40, "01/02"), (100, "Payment"), (500, "-$100.00")),
            R(218, (40, "01/11"), (100, "SPOTIFY"), (500, "$50.00")),
            T(250, "Interest Charge Calculation"),
        ]));
        Assert.Equal("Cardless", s.Issuer);
        Assert.True(s.Verified, string.Join(" | ", s.Problems.Concat(s.Checks.Select(c => $"{c.Name} {c.Expected}/{c.Found}"))));
        Assert.Equal("4321", s.Last4);
    }

    [Fact]
    public void Flattened_scanned_and_non_pdf_files_are_refused()
    {
        ReportExporter.EnsureFonts();
        using var doc = new PdfSharp.Pdf.PdfDocument();
        var page = doc.AddPage();
        using (var g = XGraphics.FromPdfPage(page)) g.DrawRectangle(XBrushes.Gray, 40, 40, 300, 400);   // an "image" with no text
        using var ms = new MemoryStream();
        doc.Save(ms);
        Assert.Contains("no readable text", Assert.Throws<SpreadsheetException>(() => PdfStatementReader.ReadLines(ms.ToArray())).Message);
        Assert.Throws<SpreadsheetException>(() => PdfStatementReader.ReadLines("not a pdf"u8.ToArray()));
    }

    [Fact]
    public async Task Pdf_statement_imports_into_the_card_with_suggested_categories_and_matching_balance()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var me = await f.Ledger.EnsurePrimaryProfileAsync();
        var card = await f.Ledger.CreateAccountAsync(me.Id, "Chase Freedom", AccountType.CreditCard, -500m, new(2025, 12, 1), last4: "1234", creditLimit: 5000m);
        var groceries = await f.CategoryIdAsync(me.Id, "Groceries");
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2025, 11, 2), Amount = -60m, Payee = "TRADER JOE'S #456", Lines = [new SplitDraft(groceries, -60m)] });

        var path = Path.Combine(f.Root.Path, "statement.pdf");
        File.WriteAllBytes(path, Pdf(ChaseModernPage(dropOne: false)));
        var file = SpreadsheetReader.Read(path);
        Assert.Equal("pdf", file.Format);
        Assert.True(file.Statement!.Verified);

        var svc = new ImportService(f.Store, new SqliteImportStore(f.Session), reason => f.Session.CreateCheckpointAsync(reason));
        var plan = await svc.PlanAsync(card.Id, file.Table, ParsedStatement.Mapping);
        Assert.Equal(5, plan.Ready);
        var tj = plan.Rows.Single(r => r.Payee!.StartsWith("TRADER JOE", StringComparison.Ordinal));
        Assert.Equal(groceries, tj.CategoryId);
        Assert.Contains("suggested", tj.Message);
        var result = await svc.CommitAsync(card.Id, file, ParsedStatement.Mapping, plan.Rows);
        Assert.Equal(5, result.Imported);
        Assert.Equal("pdf", result.Batch.Format);

        // Opening −500 (owed) − 250.00 charges + 500 payment = −250.00, the statement's new balance owed.
        var balance = (await f.Store.BalancesAsync(ProfileScope.Single(me.Id), new(2026, 1, 31))).Single(b => b.Account.Id == card.Id).Balance;
        Assert.Equal(-250.00m - 60m, balance);   // plus the earlier −60 history purchase
        var again = await svc.PlanAsync(card.Id, file.Table, ParsedStatement.Mapping);
        Assert.Equal(5, again.Duplicates);
    }
}
