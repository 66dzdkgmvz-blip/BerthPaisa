// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text;
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Data;
using BerthPaisa.App.ViewModels.Reports;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Reports;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.App.Tests.Workflows;

public class DataWorkflowTests
{
    private static T Open<T>(ShellViewModel shell, string key) where T : PageViewModel
    {
        shell.Navigate(key);
        UiHarness.WaitUntil(() => shell.CurrentPage is T { IsLoading: false }, what: key);
        return (T)shell.CurrentPage!;
    }

    private static void Confirm(UiHarness h)
    {
        UiHarness.WaitUntil(() => h.Vm.Dialog is ConfirmDialog, what: "confirm dialog");
        ((ConfirmDialog)h.Vm.Dialog!).ConfirmCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "dialog closed");
    }

    [AvaloniaFact]
    public void Import_review_undo_documents_and_report_exports()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        LedgerWorkflowTests.AddAccount(h, shell, "Checking", AccountType.Checking, "1000");
        var files = Path.Combine(h.Root, "user-files");
        Directory.CreateDirectory(files);
        var today = DateTime.Today;
        string D(int daysAgo) => today.AddDays(-daysAgo).ToString("MM/dd/yyyy");
        var csv = Path.Combine(files, "statement.csv");
        File.WriteAllText(csv, $"Posted Date,Description,Debit,Credit,Category\n{D(10)},Grocer,82.15,,Groceries\n{D(9)},Payroll,,2500.00,Salary & wages\n{D(8)},Coffee,4.50,,\nbad date,Broken,1.00,,\n");

        // ---- Import: file → mapping → preview → confirm ----
        var ss = Open<SpreadsheetsViewModel>(shell, "spreadsheets");
        h.Desktop.NextOpenPath = csv;
        ss.ChooseFileCommand.Execute(null);
        UiHarness.WaitUntil(() => ss.Step == "map", what: "mapping step");
        Assert.Equal(AmountMode.DebitCredit, ss.AmountMode!.Mode);
        Assert.Equal("Description", ss.PayeeColumn!.Name);
        Assert.Equal("Category", ss.CategoryColumn!.Name);
        h.Screenshot("60-import-mapping");
        ss.PreviewCommand.Execute(null);
        UiHarness.WaitUntil(() => ss.Step == "preview", what: "preview step");
        Assert.Equal(4, ss.Rows.Count);
        Assert.Equal(3, ss.SelectedCount);
        Assert.True(ss.Rows.Single(r => r.Number == 5).IsError);
        h.Screenshot("61-import-preview");
        ss.Rows.Single(r => r.Payee == "Coffee").Include = false;
        Assert.Equal(2, ss.SelectedCount);
        ss.CommitCommand.Execute(null);
        Confirm(h);
        UiHarness.WaitUntil(() => ss.Tab == "history" && ss.History.Count == 1, what: "history after import");
        Assert.Equal(2, ss.History[0].B.ImportedRows);
        h.Screenshot("62-import-history");

        var tx = LedgerWorkflowTests.OpenTransactions(shell, new TransactionsNavigation { ImportBatchId = ss.History[0].B.Id });
        UiHarness.WaitUntil(() => !tx.IsLoading && tx.TotalCount == 2, what: "imported rows in Transactions");

        // Re-importing the same file finds the two rows already present.
        ss = Open<SpreadsheetsViewModel>(shell, "spreadsheets");
        h.Desktop.NextOpenPath = csv;
        ss.ChooseFileCommand.Execute(null);
        UiHarness.WaitUntil(() => ss.Step == "map", what: "mapping again");
        ss.PreviewCommand.Execute(null);
        UiHarness.WaitUntil(() => ss.Step == "preview", what: "preview again");
        Assert.NotNull(ss.AlreadyImportedWarning);
        Assert.Equal(2, ss.Rows.Count(r => r.Row.Status == ImportRowStatus.Duplicate));
        Assert.Equal(1, ss.SelectedCount);                           // only the coffee that was excluded last time

        // Undo the first import from history.
        ss.ShowTabCommand.Execute("history");
        ss.UndoBatchCommand.Execute(ss.History[0]);
        Confirm(h);
        UiHarness.WaitUntil(() => ss.History.Count == 1 && ss.History[0].IsRolledBack, what: "import undone");
        var accounts = Open<ViewModels.Accounts.AccountsViewModel>(shell, "accounts");
        Assert.Equal(1000m, accounts.Groups.SelectMany(g => g.Accounts).Single(a => a.Name == "Checking").DisplayBalance);

        // ---- Documents ----
        var pdf = Path.Combine(files, "receipt.pdf");
        File.WriteAllBytes(pdf, Encoding.ASCII.GetBytes("%PDF-1.7\nWARRANTY-MARKER-9921\n%%EOF"));
        var docs = Open<DocumentsViewModel>(shell, "documents");
        Assert.True(docs.IsEmpty);
        h.Desktop.NextOpenPath = pdf;
        docs.AddCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is DocumentDialog, what: "document dialog");
        var dd = (DocumentDialog)h.Vm.Dialog!;
        dd.TaxYear = "20x6";
        dd.SaveCommand.Execute(null);
        Assert.NotNull(dd.Error);
        dd.TaxYear = today.Year.ToString();
        dd.Note = "Laptop warranty";
        dd.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "document saved");
        UiHarness.WaitUntil(() => docs.Documents.Count == 1, what: "document listed");
        Assert.Equal("Laptop warranty", docs.Documents[0].Note);
        var blob = Assert.Single(Directory.GetFiles(shell.Context.Session.Paths.Attachments));
        Assert.DoesNotContain("WARRANTY-MARKER", Encoding.ASCII.GetString(File.ReadAllBytes(blob)));
        h.Screenshot("63-documents");

        var copy = Path.Combine(files, "copy.pdf");
        h.Desktop.NextSavePath = copy;
        docs.SaveCopyCommand.Execute(docs.Documents[0]);
        UiHarness.WaitUntil(() => File.Exists(copy), what: "decrypted copy");
        Assert.Equal(File.ReadAllBytes(pdf), File.ReadAllBytes(copy));
        docs.OpenCommand.Execute(docs.Documents[0]);
        UiHarness.WaitUntil(() => Directory.Exists(h.Host.SessionTempRoot) && Directory.GetFiles(h.Host.SessionTempRoot, "*.pdf", SearchOption.AllDirectories).Length == 1, what: "temp open copy");

        // ---- Reports & exports ----
        LedgerWorkflowTests.AddAccount(h, shell, "Card", AccountType.CreditCard, "0", "3000");
        var rep = Open<ReportsViewModel>(shell, "reports");
        UiHarness.WaitUntil(() => rep.HasReport, what: "default report");
        rep.Kind = rep.Kinds.Single(k => k.Kind == ReportKind.MonthlySummary);
        UiHarness.WaitUntil(() => rep.ReportTitle == "Income & spending by month", what: "monthly report");
        rep.Kind = rep.Kinds.Single(k => k.Kind == ReportKind.TaxSummary);
        UiHarness.WaitUntil(() => rep.ReportTitle?.StartsWith("Tax summary") == true, what: "tax report");
        Assert.Equal(3, rep.Sections.Count);
        rep.ToggleTaxCategoriesCommand.Execute(null);
        UiHarness.WaitUntil(() => rep.TaxCategories.Count > 0, what: "tax categories");
        Assert.Contains(rep.TaxCategories, c => c.Label == "Health › Medical" && c.Tag.Tag == TaxTags.Medical);
        h.Screenshot("64-reports-tax");

        rep.Kind = rep.Kinds.Single(k => k.Kind == ReportKind.Register);
        UiHarness.WaitUntil(() => rep.ReportTitle == "Transaction register", what: "register");
        foreach (var fmt in new[] { "csv", "xlsx", "pdf" })
        {
            var outPath = Path.Combine(files, "register." + fmt);
            h.Desktop.NextSavePath = outPath;
            rep.ExportCommand.Execute(fmt);
            Confirm(h);
            UiHarness.WaitUntil(() => File.Exists(outPath) && rep.ExportStatus?.StartsWith("Saved") == true, what: "export " + fmt);
            Assert.True(new FileInfo(outPath).Length > 100);
        }
        Assert.Contains("Profiles: Me", File.ReadAllText(Path.Combine(files, "register.csv")));

        // Locking wipes the temporary decrypted copy.
        h.Vm.Lock();
        Assert.False(Directory.Exists(h.Host.SessionTempRoot));
    }
}
