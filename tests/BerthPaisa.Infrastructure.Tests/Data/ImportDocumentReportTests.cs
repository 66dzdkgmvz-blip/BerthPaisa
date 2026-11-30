// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.IO.Compression;
using System.Text;
using BerthPaisa.Application.Documents;
using BerthPaisa.Application.Import;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Reports;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Export;
using BerthPaisa.Infrastructure.Import;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Tests.Ledger;
using ClosedXML.Excel;

namespace BerthPaisa.Infrastructure.Tests.Data;

public class SpreadsheetReaderTests
{
    [Fact]
    public void Csv_with_bom_semicolons_quotes_and_latin1_is_read()
    {
        var utf8 = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Date;Description;Amount\r\n2026-01-02;\"Café; Main St\";-4,50\r\n\r\n2026-01-03;Rent;-1500\r\n")).ToArray();
        var t = SpreadsheetReader.ReadCsv(utf8);
        Assert.Equal(["Date", "Description", "Amount"], t.Headers);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("Café; Main St", t.Rows[0][1]);

        var latin1 = Encoding.Latin1.GetBytes("Date,Payee,Amount\n2026-01-02,Caf\u00e9,-4.50\n");
        Assert.Equal("Café", SpreadsheetReader.ReadCsv(latin1).Rows[0][1]);

        var noHeader = SpreadsheetReader.ReadCsv(Encoding.UTF8.GetBytes("2026-01-02,Coffee,-4.50\n"), hasHeader: false);
        Assert.Equal(["Column 1", "Column 2", "Column 3"], noHeader.Headers);
        Assert.Single(noHeader.Rows);
    }

    [Fact]
    public void Overlong_cells_are_refused()
    {
        var csv = Encoding.UTF8.GetBytes("Date,Payee,Amount\n2026-01-02," + new string('x', ImportPlanner.MaxCellLength + 10) + ",-1\n");
        var ex = Assert.Throws<SpreadsheetException>(() => SpreadsheetReader.ReadCsv(csv));
        Assert.Contains("4,000", ex.Message);
    }

    [Fact]
    public void Xlsx_dates_numbers_and_cached_formula_values_are_read_without_evaluating()
    {
        using var root = new TempDataRoot();
        var path = Path.Combine(root.Path, "statement.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Activity");
            ws.Cell(1, 1).SetValue("Date"); ws.Cell(1, 2).SetValue("Description"); ws.Cell(1, 3).SetValue("Amount");
            ws.Cell(2, 1).SetValue(new DateTime(2026, 2, 3)); ws.Cell(2, 2).SetValue("Groceries"); ws.Cell(2, 3).SetValue(-82.15);
            ws.Cell(3, 1).SetValue(new DateTime(2026, 2, 4)); ws.Cell(3, 2).SetValue("=HYPERLINK(\"http://example.invalid\")"); ws.Cell(3, 3).FormulaA1 = "1+1";
            wb.SaveAs(path);
        }
        var file = SpreadsheetReader.Read(path);
        Assert.Equal("xlsx", file.Format);
        Assert.Equal("2026-02-03", file.Table.Rows[0][0]);
        Assert.Equal("-82.15", file.Table.Rows[0][2]);
        Assert.Equal("=HYPERLINK(\"http://example.invalid\")", file.Table.Rows[1][1]);   // text stays text
        Assert.Equal(64, file.Sha256.Length);
    }

    [Fact]
    public void Macro_workbooks_unknown_types_and_fake_xlsx_are_refused()
    {
        using var root = new TempDataRoot();
        var macro = Path.Combine(root.Path, "macro.xlsx");
        using (var zip = ZipFile.Open(macro, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open())) w.Write("<Types/>");
            using (var w = new StreamWriter(zip.CreateEntry("xl/vbaProject.bin").Open())) w.Write("not really vba");
        }
        Assert.Contains("macros", Assert.Throws<SpreadsheetException>(() => SpreadsheetReader.Read(macro)).Message);

        var fake = Path.Combine(root.Path, "fake.xlsx");
        File.WriteAllText(fake, "this is not a zip");
        Assert.Throws<SpreadsheetException>(() => SpreadsheetReader.Read(fake));

        var exe = Path.Combine(root.Path, "tool.exe");
        File.WriteAllText(exe, "MZ");
        Assert.Throws<SpreadsheetException>(() => SpreadsheetReader.Read(exe));
        var xlsm = Path.Combine(root.Path, "book.xlsm");
        File.WriteAllText(xlsm, "x");
        Assert.Contains("without macros", Assert.Throws<SpreadsheetException>(() => SpreadsheetReader.Read(xlsm)).Message);
    }

    [Fact]
    public void Zip_bombs_are_refused_before_parsing()
    {
        using var root = new TempDataRoot();
        var bomb = Path.Combine(root.Path, "bomb.xlsx");
        using (var zip = ZipFile.Open(bomb, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.SmallestSize).Open();
            var block = new byte[1024 * 1024];
            for (var i = 0; i < 320; i++) s.Write(block);   // 320 MB of zeros, a few hundred KB compressed
        }
        Assert.True(new FileInfo(bomb).Length < 5 * 1024 * 1024);
        var ex = Assert.Throws<SpreadsheetException>(() => SpreadsheetReader.Read(bomb));
        Assert.Contains("300 MB", ex.Message);
    }
}

public class ImportIntegrationTests
{
    private static ImportService Service(LedgerFixture f, List<string>? checkpoints = null) =>
        new(f.Store, new SqliteImportStore(f.Session), async reason => { checkpoints?.Add(reason); await f.Session.CreateCheckpointAsync(reason); });

    private static ImportFile Csv(string text, string name = "jan.csv") =>
        new(name, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))), "csv", SpreadsheetReader.ReadCsv(Encoding.UTF8.GetBytes(text)));

    private const string January = "Date,Description,Amount,Category\n2026-01-03,Coffee Shop,-4.50,Coffee\n2026-01-05,Grocer,-82.15,Groceries\n2026-01-09,Payroll,2500.00,Salary & wages\n2026-01-10,???,abc,\n";

    [Fact]
    public async Task Commit_writes_all_rows_with_categories_after_a_checkpoint_and_rollback_removes_them()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var checkpoints = new List<string>();
        var svc = Service(f, checkpoints);
        var file = Csv(January);
        var mapping = ImportPlanner.GuessMapping(file.Table);
        Assert.Equal(3, mapping.CategoryColumn);
        var plan = await svc.PlanAsync(checking.Id, file.Table, mapping);
        Assert.Equal(3, plan.Ready);
        Assert.Equal(1, plan.Errors);

        var result = await svc.CommitAsync(checking.Id, file, mapping, plan.Rows);
        Assert.Equal(3, result.Imported);
        Assert.Equal(1, result.SkippedErrors);
        Assert.Equal(["pre-import"], checkpoints);
        Assert.Contains(f.Session.Checkpoints.List(), c => c.Reason == "pre-import" && c.Verified);

        var scope = ProfileScope.Single(me.Id);
        var page = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, ImportBatchId = result.Batch.Id });
        Assert.Equal(3, page.TotalCount);
        Assert.Contains(page.Rows, r => r.CategoryLabel == "Dining out › Coffee");
        Assert.Contains(page.Rows, r => r.CategoryLabel == "Salary & wages");
        var balance = (await f.Store.BalancesAsync(scope, new(2026, 1, 31))).Single(b => b.Account.Id == checking.Id).Balance;
        Assert.Equal(2000m - 4.50m - 82.15m + 2500m, balance);

        var flow = await f.Ledger.CashFlowAsync(scope, new(2026, 1, 1), new(2026, 1, 31), new CashFlowOptions());
        Assert.Equal(2500m, flow.Income);
        Assert.Equal(86.65m, flow.GrossSpending);

        // History, then a second import of the same file finds every row present.
        var batch = Assert.Single(await svc.Store.BatchesAsync(scope));
        Assert.Equal((3, 3, 0), (batch.ImportedRows, batch.ActiveRows, batch.EditedRows));
        Assert.Equal("jan.csv", batch.FileName);
        Assert.NotNull(await svc.Store.LastImportOfFileAsync(checking.Id, file.Sha256));
        var again = await svc.PlanAsync(checking.Id, file.Table, mapping);
        Assert.Equal(3, again.Duplicates);
        Assert.Empty(again.Included);

        // Rollback removes exactly the batch and restores the balance; a second rollback is refused.
        Assert.Equal(3, await svc.RollbackAsync(result.Batch.Id));
        Assert.Equal(2000m, (await f.Store.BalancesAsync(scope, new(2026, 1, 31))).Single(b => b.Account.Id == checking.Id).Balance);
        var rolled = Assert.Single(await svc.Store.BatchesAsync(scope));
        Assert.NotNull(rolled.RolledBackUtc);
        Assert.Equal(0, rolled.ActiveRows);
        await Assert.ThrowsAsync<ValidationException>(() => svc.RollbackAsync(result.Batch.Id));
        Assert.Contains(await f.Store.AuditAsync(result.Batch.Id.ToString(), 10), a => a.Action == "delete");
    }

    [Fact]
    public async Task Rollback_leaves_manual_transactions_untouched_and_reports_edited_rows()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 1, 4), Amount = -20m, Payee = "Manual entry" });
        var svc = Service(f);
        var file = Csv(January);
        var mapping = ImportPlanner.GuessMapping(file.Table);
        var result = await svc.CommitAsync(checking.Id, file, mapping, (await svc.PlanAsync(checking.Id, file.Table, mapping)).Rows);
        var scope = ProfileScope.Single(me.Id);
        var imported = (await f.Store.QueryAsync(new TransactionQuery { Scope = scope, ImportBatchId = result.Batch.Id })).Rows.First(r => r.Payee == "Grocer");
        await f.Ledger.SaveAsync(new TransactionDraft { Id = imported.Id, AccountId = checking.Id, Date = imported.Date, Amount = imported.Amount, Payee = "Grocer (edited)" });
        Assert.Equal(1, (await svc.Store.BatchAsync(result.Batch.Id))!.EditedRows);

        await svc.RollbackAsync(result.Batch.Id);
        var left = (await f.Store.QueryAsync(new TransactionQuery { Scope = scope })).Rows;
        Assert.Equal("Manual entry", Assert.Single(left).Payee);
    }

    [Fact]
    public async Task A_failing_commit_writes_nothing()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var store = new SqliteImportStore(f.Session);
        var batchId = Guid.CreateVersion7();
        var good = new Transaction(Guid.CreateVersion7(), me.Id, checking.Id, new(2026, 1, 2), -5m, "USD", "ok", null, TransactionKind.Standard, TransactionStatus.Cleared,
            [new Split(Guid.CreateVersion7(), null, -5m)], ImportBatchId: batchId);
        var wrongAccount = good with { Id = Guid.CreateVersion7(), AccountId = card.Id, Splits = [new Split(Guid.CreateVersion7(), null, -5m)] };
        var record = new ImportBatchRecord(batchId, me.Id, checking.Id, "x.csv", "00", "csv", 2, 2, 0, 0, "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitAsync(record, [(good, "a"), (wrongAccount, "b")]));
        Assert.Equal(0, (await f.Store.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(me.Id) })).TotalCount);
        Assert.Empty(await store.BatchesAsync(ProfileScope.Single(me.Id)));
    }

    [Fact]
    public async Task Debit_credit_files_into_a_card_and_user_exclusions_are_respected()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, _, card) = await f.BasicAsync();
        var svc = Service(f);
        var file = Csv("Posted,Merchant,Debit,Credit\n01/02/2026,Airline,450.00,\n01/04/2026,Payment Thank You,,200.00\n01/06/2026,Bookshop,12.00,\n");
        var mapping = ImportPlanner.GuessMapping(file.Table) with { DateFormat = "MM/dd/yyyy" };
        var plan = await svc.PlanAsync(card.Id, file.Table, mapping);
        Assert.Equal(3, plan.Ready);
        var reviewed = plan.Rows.Select(r => r.Payee == "Bookshop" ? r with { Include = false } : r).ToList();
        var result = await svc.CommitAsync(card.Id, file, mapping, reviewed);
        Assert.Equal(2, result.Imported);
        Assert.Equal(1, result.Excluded);
        var owed = (await f.Store.BalancesAsync(ProfileScope.Single(me.Id), new(2026, 1, 31))).Single(b => b.Account.Id == card.Id).Balance;
        Assert.Equal(-250m, owed);   // 450 charged, 200 paid
        await Assert.ThrowsAsync<ValidationException>(() => svc.CommitAsync(card.Id, file, mapping, reviewed.Select(r => r with { Include = false }).ToList()));
    }

    [Fact]
    public async Task Mapping_validation_rejects_missing_and_out_of_range_columns()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (_, checking, _) = await f.BasicAsync();
        var file = Csv(January);
        var svc = Service(f);
        await Assert.ThrowsAsync<ValidationException>(() => svc.PlanAsync(checking.Id, file.Table, new ImportMapping(0, AmountMode.Signed, null, null, null, 1, null, null, "yyyy-MM-dd")));
        await Assert.ThrowsAsync<ValidationException>(() => svc.PlanAsync(checking.Id, file.Table, new ImportMapping(0, AmountMode.Signed, 9, null, null, 1, null, null, "yyyy-MM-dd")));
        await Assert.ThrowsAsync<ValidationException>(() => svc.PlanAsync(checking.Id, file.Table, new ImportMapping(0, AmountMode.Signed, 2, null, null, 1, null, null, "dd-yyyy")));
        Assert.Equal("evil.csv", ImportService.SafeName(@"..\..\Windows\evil.csv"));
    }
}

public class DocumentTests
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n% receipt for SECRET-MARKER-4471 total 42.00\n%%EOF");

    [Fact]
    public async Task Attachments_are_encrypted_on_disk_round_trip_and_detect_tampering()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var tx = (await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 1, 2), Amount = -42m, Payee = "Store" }))[0];
        var svc = new DocumentService(f.Store, new SqliteAttachmentStore(f.Session));

        var a = await svc.AddAsync(me.Id, @"C:\Users\someone\Downloads\..\receipt.pdf", Pdf, transactionId: tx.Id, note: "Warranty", taxYear: 2026);
        Assert.Equal("receipt.pdf", a.FileName);
        Assert.Equal(Pdf.Length, a.SizeBytes);
        Assert.StartsWith("2026-01-02 · Store", a.LinkedTo);
        Assert.Single(await svc.Store.ListAsync(ProfileScope.Single(me.Id), tx.Id));
        Assert.Equal(Pdf, await svc.Store.ReadAsync(a.Id));

        // On disk: one blob named by id, with no plaintext.
        var blob = Assert.Single(Directory.GetFiles(f.Session.Paths.Attachments));
        Assert.Equal(a.Id.ToString("N") + ".bin", Path.GetFileName(blob));
        var raw = File.ReadAllBytes(blob);
        Assert.Equal(-1, Encoding.ASCII.GetString(raw).IndexOf("SECRET-MARKER", StringComparison.Ordinal));
        Assert.False(raw.AsSpan().StartsWith("%PDF"u8));

        // Flip one byte: the read is refused rather than returning altered content.
        raw[raw.Length / 2] ^= 0x01;
        File.WriteAllBytes(blob, raw);
        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => svc.Store.ReadAsync(a.Id));

        // A blob copied onto another attachment's name fails (AAD binds content to its id).
        var b = await svc.AddAsync(me.Id, "b.pdf", Pdf);
        File.Copy(Path.Combine(f.Session.Paths.Attachments, b.Id.ToString("N") + ".bin"), blob, overwrite: true);
        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => svc.Store.ReadAsync(a.Id));

        await svc.Store.DeleteAsync(b.Id);
        Assert.False(File.Exists(Path.Combine(f.Session.Paths.Attachments, b.Id.ToString("N") + ".bin")));
        Assert.Single(await svc.Store.ListAsync(ProfileScope.Single(me.Id)));
    }

    [Theory]
    [InlineData("invoice.exe", "MZ\u0090\u0000")]
    [InlineData("invoice.pdf", "MZ\u0090\u0000")]
    [InlineData("photo.png", "%PDF-1.4")]
    [InlineData("notes.txt", "MZ\u0090\u0000")]
    [InlineData("script.ps1", "Write-Host hi")]
    public async Task Disallowed_or_disguised_files_are_refused(string name, string content)
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, _, _) = await f.BasicAsync();
        var svc = new DocumentService(f.Store, new SqliteAttachmentStore(f.Session));
        await Assert.ThrowsAsync<ValidationException>(() => svc.AddAsync(me.Id, name, Encoding.Latin1.GetBytes(content)));
        Assert.Empty(Directory.Exists(f.Session.Paths.Attachments) ? Directory.GetFiles(f.Session.Paths.Attachments) : []);
    }

    [Fact]
    public async Task Attachments_cannot_be_linked_across_profiles()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var partner = await f.Ledger.CreateProfileAsync("Partner", ProfileKind.Partner);
        var svc = new DocumentService(f.Store, new SqliteAttachmentStore(f.Session));
        await Assert.ThrowsAsync<ValidationException>(() => svc.AddAsync(partner.Id, "r.pdf", Pdf, accountId: checking.Id));
        Assert.Empty(await svc.Store.ListAsync(ProfileScope.Single(partner.Id)));
        Assert.Equal("document.pdf", DocumentService.SafeFileName("CON.pdf"));
        Assert.Equal("a_b.pdf", DocumentService.SafeFileName("a:b.pdf"));
    }
}

public class ReportTests
{
    private static ReportService Reports(LedgerFixture f) =>
        new(f.Store, new InvestmentService(f.Store, new SqliteInvestmentStore(f.Session), () => LedgerFixture.Today), () => DateTimeOffset.UtcNow);

    private static async Task<(Profile Me, Profile Partner, Account Checking)> SeedAsync(LedgerFixture f)
    {
        var (me, checking, card) = await f.BasicAsync();
        var partner = await f.Ledger.CreateProfileAsync("Partner", ProfileKind.Partner);
        var pAcct = await f.Ledger.CreateAccountAsync(partner.Id, "Partner Checking", AccountType.Checking, 500m, new(2026, 1, 1));
        var groceries = await f.CategoryIdAsync(me.Id, "Groceries");
        var salary = await f.CategoryIdAsync(me.Id, "Salary & wages");
        var medical = await f.CategoryIdAsync(me.Id, "Medical");
        var charity = await f.CategoryIdAsync(me.Id, "Gifts & donations");
        var friend = await f.Ledger.GetOrCreateCounterpartyAsync(me.Id, "Sam");
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 1, 15), Amount = 3000m, Payee = "=cmd|' /C calc'!A0", Lines = [new SplitDraft(salary, 3000m)] });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 1, 20), Amount = -200m, Payee = "Grocer",
            Lines = [new SplitDraft(groceries, -150m), new SplitDraft(groceries, -50m, Owner: SplitOwner.Other, CounterpartyId: friend.Id)] });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 2, 3), Amount = -120m, Payee = "Clinic", Lines = [new SplitDraft(medical, -120m)] });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 2, 10), Amount = -75m, Payee = "Food bank", Lines = [new SplitDraft(charity, -75m)] });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 2, 12), Amount = -150m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = pAcct.Id, Date = new(2026, 1, 21), Amount = -999m, Payee = "Partner purchase" });
        return (me, partner, checking);
    }

    [Fact]
    public async Task Reports_follow_accounting_rules_and_stay_inside_the_profile_scope()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, partner, _) = await SeedAsync(f);
        var reports = Reports(f);
        var mine = new ReportRequest(ReportKind.SpendingByCategory, ProfileScope.Single(me.Id), "Me", new(2026, 1, 1), new(2026, 3, 31), new CashFlowOptions());

        var spending = await reports.BuildAsync(mine);
        var totals = spending.Sections[0].Totals!;
        Assert.Equal(150m + 120m + 75m, totals[1]);               // personal share only; transfer is not spending; partner excluded
        Assert.Equal("Groceries", spending.Sections[0].Rows[0][0]);
        var gross = await reports.BuildAsync(mine with { Options = new CashFlowOptions(PersonalSpendingExcludesOthersShare: false) });
        Assert.Equal(395m, gross.Sections[0].Totals![1]);

        var monthly = await reports.BuildAsync(mine with { Kind = ReportKind.MonthlySummary });
        var jan = monthly.Sections[0].Rows.Single(r => (string)r[0]! == "2026-01");
        Assert.Equal((3000m, 200m, 150m, 2850m), ((decimal)jan[1]!, (decimal)jan[2]!, (decimal)jan[3]!, (decimal)jan[4]!));

        var register = await reports.BuildAsync(mine with { Kind = ReportKind.Register });
        Assert.Equal(6, register.RowCount);                         // incl. both transfer legs; no partner rows
        Assert.DoesNotContain(register.Sections[0].Rows, r => r.Contains("Partner purchase"));
        var both = await reports.BuildAsync(mine with { Kind = ReportKind.Register, Scope = ProfileScope.All([me.Id, partner.Id]), ScopeLabel = "Me, Partner" });
        Assert.Equal(7, both.RowCount);
        Assert.Equal("Profile", both.Sections[0].Columns[0].Header);

        var nw = await reports.BuildAsync(mine with { Kind = ReportKind.NetWorthByMonth });
        Assert.Equal(3, nw.RowCount);
        var febEnd = nw.Sections[0].Rows[1];
        Assert.Equal(new DateOnly(2026, 2, 28), febEnd[0]);
        // Checking 2000 + 3000 − 120 − 75 − 150 = 4655; card owes 200 − 150 = 50.
        Assert.Equal((4655m, 50m, 4605m), ((decimal)febEnd[1]!, (decimal)febEnd[2]!, (decimal)febEnd[3]!));
    }

    [Fact]
    public async Task Tax_summary_groups_income_investments_and_tagged_spending()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, _, _) = await SeedAsync(f);
        var inv = new InvestmentService(f.Store, new SqliteInvestmentStore(f.Session), () => LedgerFixture.Today);
        var brokerage = await f.Ledger.CreateAccountAsync(me.Id, "Brokerage", AccountType.Investment, 10000m, new(2024, 1, 1));
        var sec = new Security(Guid.CreateVersion7(), "ABC", "ABC Corp", AssetClass.Stock);
        await inv.Store.SaveSecurityAsync(sec);
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, sec.Id, new(2024, 3, 1), InvestmentTxnType.Buy, 10, 100));
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, sec.Id, new(2026, 1, 10), InvestmentTxnType.Buy, 10, 150));
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, sec.Id, new(2026, 3, 1), InvestmentTxnType.Sell, 15, 160));
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, sec.Id, new(2026, 4, 1), InvestmentTxnType.Dividend, Amount: 12.34m));

        var tax = await Reports(f).BuildAsync(new ReportRequest(ReportKind.TaxSummary, ProfileScope.Single(me.Id), "Me", new(2026, 1, 1), new(2026, 12, 31), new CashFlowOptions(), TaxYear: 2026));
        Assert.Equal("Tax summary 2026", tax.Title);
        Assert.Equal(3000m, tax.Sections[0].Totals![1]);
        var invRows = tax.Sections[1].Rows.ToDictionary(r => (string)r[0]!, r => (decimal)r[1]!);
        Assert.Equal(12.34m, invRows["Dividends (investment accounts)"]);
        // FIFO: 10 long-term shares (cost 1000, proceeds 1600) and 5 short-term (cost 750, proceeds 800).
        Assert.Equal(600m, invRows["Long-term gains/losses (held > 1 year)"]);
        Assert.Equal(50m, invRows["Short-term gains/losses (held ≤ 1 year)"]);
        var tagged = tax.Sections[2].Rows.ToDictionary(r => (string)r[0]!, r => (decimal)r[1]!);
        Assert.Equal(120m, tagged["Medical & dental"]);
        Assert.Equal(75m, tagged["Charitable donations"]);
        Assert.Contains(tax.Notes, n => n.StartsWith("Not tax advice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Exports_neutralise_formulas_and_label_the_scope()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, _, _) = await SeedAsync(f);
        var report = await Reports(f).BuildAsync(new ReportRequest(ReportKind.Register, ProfileScope.Single(me.Id), "Me", new(2026, 1, 1), new(2026, 3, 31), new CashFlowOptions()));

        var csv = Encoding.UTF8.GetString(ReportExporter.ToCsv(report));
        Assert.Contains("Profiles: Me", csv);
        Assert.Contains("Created by Berth and VP", csv);
        Assert.Contains("'=cmd|' /C calc'!A0", csv);
        Assert.DoesNotContain(",=cmd", csv);
        Assert.Contains("-150.00", csv);                             // numbers are not prefixed

        using var root = new TempDataRoot();
        var xlsx = Path.Combine(root.Path, "r.xlsx");
        ReportExporter.Export(report, ExportFormat.Xlsx, xlsx);
        using (var wb = new XLWorkbook(xlsx))
        {
            var cells = wb.Worksheet(1).CellsUsed().ToList();
            var evil = cells.Single(c => c.GetString().Contains("cmd|", StringComparison.Ordinal));
            Assert.False(evil.HasFormula);
            Assert.Contains(cells, c => c.DataType == XLDataType.Number && c.GetDouble() == 3000);
            Assert.Contains(cells, c => c.GetString() == "Profiles: Me");
        }

        var pdf = Path.Combine(root.Path, "r.pdf");
        ReportExporter.Export(report, ExportFormat.Pdf, pdf);
        var bytes = File.ReadAllBytes(pdf);
        Assert.True(bytes.AsSpan().StartsWith("%PDF-"u8));
        Assert.True(bytes.Length > 1000);
        Assert.Equal("'+1", ReportExporter.NeutraliseFormula("+1"));
        Assert.Equal("'@SUM(A1)", ReportExporter.NeutraliseFormula("@SUM(A1)"));
        Assert.Equal("Coffee", ReportExporter.NeutraliseFormula("Coffee"));
    }
}
