// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Import;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Reports;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Infrastructure.Export;
using BerthPaisa.Infrastructure.Import;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Data;

public sealed record ColumnOption(int? Index, string Name)
{
    public static readonly ColumnOption None = new(null, "— not in file —");
    public override string ToString() => Name;
}

public sealed record AmountModeOption(AmountMode Mode, string Name);

public sealed partial class ImportRowVm(ImportRow row) : ObservableObject
{
    public ImportRow Row { get; private set; } = row;
    public int Number => Row.RowNumber;
    public string Date => Row.Date is DateOnly d ? Fmt.Date(d) : "—";
    public string Payee => Row.Payee ?? "";
    public string AmountText => Row.Amount is decimal a ? MoneyMath.Format(a, showPlus: true) : "—";
    public bool IsInflow => Row.Amount > 0;
    public string Category => Row.CategoryText ?? "";
    public string Status => Row.Status switch
    {
        ImportRowStatus.Ready => "Ready",
        ImportRowStatus.Duplicate => "Already imported",
        ImportRowStatus.PossibleDuplicate => "Possible duplicate",
        _ => "Error",
    };
    public bool IsError => Row.Status == ImportRowStatus.Error;
    public bool IsWarning => Row.Status is ImportRowStatus.Duplicate or ImportRowStatus.PossibleDuplicate;
    public bool CanInclude => !IsError;
    public string Message => Row.Message ?? "";

    [ObservableProperty] public partial bool Include { get; set; } = row.Include;

    public ImportRow ToReviewed() => Row with { Include = Include && !IsError };
}

public sealed record ImportBatchVm(ImportBatch B)
{
    public string Title => $"{B.FileName} → {B.AccountName}";
    public string When => B.CreatedUtc.LocalDateTime.ToString("MMM d, yyyy h:mm tt", CultureInfo.CurrentCulture);
    public string Counts => $"{B.ImportedRows} imported · {B.SkippedDuplicates} duplicate(s) skipped · {B.SkippedErrors} error row(s)";
    public bool IsRolledBack => B.RolledBackUtc is not null;
    public bool CanUndo => !IsRolledBack;
    public string State => IsRolledBack ? $"Undone {B.RolledBackUtc!.Value.LocalDateTime:MMM d, yyyy}" : B.EditedRows > 0 ? $"{B.ActiveRows} active, {B.EditedRows} edited since import" : $"{B.ActiveRows} active";
}

/// <summary>Spreadsheet Center: guided import (file → mapping → preview → import), import history with undo, and transaction export.</summary>
public sealed partial class SpreadsheetsViewModel : WorkspacePageViewModel
{
    private ImportFile? _file;
    private string? _path;

    public SpreadsheetsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell)
    {
        ExportPeriod = PeriodOption.All[3];
        _ = RefreshAsync();
    }

    public override string Title => "Spreadsheet Center";

    [ObservableProperty] public partial string Tab { get; set; } = "import";
    [ObservableProperty] public partial string Step { get; set; } = "file";
    [ObservableProperty] public partial IReadOnlyList<AccountOption> Accounts { get; set; } = [];
    [ObservableProperty] public partial AccountOption? Account { get; set; }
    [ObservableProperty] public partial bool HasHeader { get; set; } = true;
    [ObservableProperty] public partial IReadOnlyList<string> Sheets { get; set; } = [];
    [ObservableProperty] public partial string? Sheet { get; set; }
    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial string? FileStatus { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    /// <summary>For PDF card statements: what was read and how it reconciled.</summary>
    [ObservableProperty] public partial string? StatementSummary { get; set; }
    private IReadOnlyList<Account> _accountList = [];

    // Mapping
    [ObservableProperty] public partial IReadOnlyList<ColumnOption> Columns { get; set; } = [];
    [ObservableProperty] public partial ColumnOption? DateColumn { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesDebitCredit))] public partial AmountModeOption? AmountMode { get; set; }
    [ObservableProperty] public partial ColumnOption? AmountColumn { get; set; }
    [ObservableProperty] public partial ColumnOption? DebitColumn { get; set; }
    [ObservableProperty] public partial ColumnOption? CreditColumn { get; set; }
    [ObservableProperty] public partial ColumnOption? PayeeColumn { get; set; }
    [ObservableProperty] public partial ColumnOption? MemoColumn { get; set; }
    [ObservableProperty] public partial ColumnOption? CategoryColumn { get; set; }
    [ObservableProperty] public partial string DateFormat { get; set; } = "yyyy-MM-dd";
    [ObservableProperty] public partial string? DateHint { get; set; }
    [ObservableProperty] public partial IReadOnlyList<IReadOnlyList<string>> Sample { get; set; } = [];
    [ObservableProperty] public partial string SampleHeader { get; set; } = "";
    public IReadOnlyList<string> DateFormats => ImportPlanner.DateFormats;
    public IReadOnlyList<AmountModeOption> AmountModes { get; } =
    [
        new(Domain.Import.AmountMode.Signed, "One column: negative = money out"),
        new(Domain.Import.AmountMode.SignedInverted, "One column: positive = money out (card statements)"),
        new(Domain.Import.AmountMode.DebitCredit, "Separate debit and credit columns"),
    ];
    public bool UsesDebitCredit => AmountMode?.Mode == Domain.Import.AmountMode.DebitCredit;

    // Preview
    [ObservableProperty] public partial IReadOnlyList<ImportRowVm> Rows { get; set; } = [];
    [ObservableProperty] public partial string PreviewSummary { get; set; } = "";
    [ObservableProperty] public partial string? AlreadyImportedWarning { get; set; }
    [ObservableProperty] public partial bool ShowProblemsOnly { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ImportRowVm> VisibleRows { get; set; } = [];
    public int SelectedCount => Rows.Count(r => r.Include && !r.IsError);

    // History
    [ObservableProperty] public partial IReadOnlyList<ImportBatchVm> History { get; set; } = [];

    // Export
    public PeriodOption[] Periods => PeriodOption.All;
    [ObservableProperty] public partial PeriodOption ExportPeriod { get; set; }
    [ObservableProperty] public partial AccountOption? ExportAccount { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AccountOption> ExportAccounts { get; set; } = [];
    [ObservableProperty] public partial string? ExportStatus { get; set; }

    partial void OnShowProblemsOnlyChanged(bool value) => UpdateVisible();

    private void UpdateVisible() => VisibleRows = ShowProblemsOnly ? Rows.Where(r => r.IsError || r.IsWarning).ToList() : Rows;

    protected override async Task LoadAsync()
    {
        var accounts = await Ctx.Store.AccountsAsync(Ctx.Scope);
        _accountList = accounts;
        Accounts = accounts.Select(a => new AccountOption(a.Id, Ctx.IsOverview ? $"{a.Name} ({Ctx.ProfileName(a.ProfileId)})" : a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList();
        Account = Accounts.FirstOrDefault(a => a.Id == Account?.Id) ?? Accounts.FirstOrDefault();
        ExportAccounts = [AccountOption.AllAccounts, .. (await Ctx.Store.AccountsAsync(Ctx.Scope)).Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type))];
        ExportAccount = ExportAccounts.FirstOrDefault(a => a.Id == ExportAccount?.Id) ?? ExportAccounts[0];
        History = (await Ctx.Import.Store.BatchesAsync(Ctx.Scope)).Select(b => new ImportBatchVm(b)).ToList();
    }

    [RelayCommand] private void ShowTab(string tab) => Tab = tab;

    [RelayCommand]
    private void StartOver()
    {
        _file = null;
        _path = null;
        FileName = FileStatus = Error = AlreadyImportedWarning = null;
        Rows = VisibleRows = [];
        Sheets = [];
        Step = "file";
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        Error = null;
        var path = await Ctx.Main.Desktop.PickOpenFileAsync("Choose a bank or card export", new FileType("Statements and spreadsheets", "*.pdf", "*.csv", "*.xlsx", "*.txt"));
        if (path is null) return;
        _path = path;
        Sheets = [];
        Sheet = null;
        if (path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Sheets = await Task.Run(() => SpreadsheetReader.SheetNames(path));
                Sheet = Sheets.FirstOrDefault();
            }
            catch (SpreadsheetException ex) { Error = ex.Message; return; }
        }
        await LoadFileAsync();
    }

    [RelayCommand]
    private async Task LoadFileAsync()
    {
        if (_path is null) return;
        Error = null;
        FileStatus = "Reading…";
        try
        {
            var path = _path;
            var sheet = Sheet;
            var header = HasHeader;
            _file = await Task.Run(() => SpreadsheetReader.Read(path, sheet, header));
        }
        catch (SpreadsheetException ex) { Error = ex.Message; FileStatus = null; return; }
        catch (IOException) { Error = "The file couldn't be read. Close it in other programs and try again."; FileStatus = null; return; }
        FileName = _file.FileName;
        StatementSummary = null;
        if (_file.Statement is { } st) { await UseStatementAsync(st); return; }
        if (_file.Table.Rows.Count == 0) { Error = "The file has no data rows."; FileStatus = null; return; }
        FileStatus = $"{_file.Table.Rows.Count:N0} row(s), {_file.Table.Headers.Count} column(s)" + (_file.Table.SheetName is null ? "" : $" from “{_file.Table.SheetName}”");
        Columns = [ColumnOption.None, .. _file.Table.Headers.Select((h, i) => new ColumnOption(i, h))];
        SampleHeader = string.Join("  |  ", _file.Table.Headers);
        Sample = _file.Table.Rows.Take(5).ToList();
        var guess = ImportPlanner.GuessMapping(_file.Table);
        if (Account?.Id is Guid aid && ImportService.DeserializeMapping(await Ctx.Settings.GetAsync(MappingKey(aid, _file.Table.Headers))) is { } saved) guess = saved;
        ApplyMapping(guess);
        Step = "map";
    }

    /// <summary>
    /// A PDF card statement: refuse it unless it reconciles with its own printed totals; otherwise pick the card by its last four
    /// digits and go straight to the preview (the layout is known, so there are no columns to map).
    /// </summary>
    private async Task UseStatementAsync(ParsedStatement st)
    {
        var period = st.PeriodStart is DateOnly s ? $"{s:MMM d, yyyy} – {st.PeriodEnd:MMM d, yyyy}" : $"closing {st.PeriodEnd:MMM d, yyyy}";
        var checks = string.Join(" · ", st.Checks.Select(c => c.Ok ? $"{c.Name} ✓" : $"{c.Name}: statement {MoneyMath.Format(c.Expected)}, found {MoneyMath.Format(c.Found)}"));
        if (!st.Verified)
        {
            FileStatus = $"{st.Issuer} statement, {period}: {st.Transactions.Count} transaction(s) read.";
            Error = "This statement wasn't imported because what was read doesn't match the statement's own totals, so it can't be trusted. "
                    + string.Join(" ", st.Problems) + (checks.Length > 0 ? " " + checks + "." : "")
                    + " You can download the transactions as CSV from your bank instead, or report this layout (section names only, no amounts).";
            Ctx.Host.Log.Info("import.statement.rejected", ("provider", st.Issuer.Replace(" ", "").Replace(".", "")), ("count", st.Transactions.Count), ("problems", st.Problems.Count + st.Checks.Count(c => !c.Ok)));
            return;
        }
        StatementSummary = $"{st.Issuer} statement {period}{(st.Last4 is null ? "" : $", card ending {st.Last4}")}. All totals match: {checks}. "
                           + $"{st.Transactions.Count} transaction(s): {MoneyMath.Format(st.Charges)} in charges, {MoneyMath.Format(st.Credits)} in payments and credits.";
        FileStatus = $"{st.Issuer} statement, {period} · verified";
        if (st.Last4 is not null && _accountList.FirstOrDefault(a => a.Last4 == st.Last4 && a.Type == AccountType.CreditCard) is { } match)
            Account = Accounts.FirstOrDefault(a => a.Id == match.Id) ?? Account;
        Columns = [ColumnOption.None, .. _file!.Table.Headers.Select((h, i) => new ColumnOption(i, h))];
        ApplyMapping(ParsedStatement.Mapping);
        if (Account?.Type != AccountType.CreditCard)
        {
            Error = st.Last4 is null
                ? "Choose the credit card account this statement belongs to, then press Preview."
                : $"No credit card account ending {st.Last4} was found. Choose the card account (or add its last four digits in Accounts), then press Preview.";
            Step = "map";
            return;
        }
        await PreviewAsync();
    }

    private static string MappingKey(Guid accountId, IReadOnlyList<string> headers) =>
        $"import.mapping.{accountId:N}.{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\u001f', headers))))[..16]}";

    private ColumnOption Col(int? i) => Columns.FirstOrDefault(c => c.Index == i) ?? ColumnOption.None;

    private void ApplyMapping(ImportMapping m)
    {
        DateColumn = Col(m.DateColumn);
        AmountMode = AmountModes.First(a => a.Mode == m.AmountMode);
        AmountColumn = Col(m.AmountColumn);
        DebitColumn = Col(m.DebitColumn);
        CreditColumn = Col(m.CreditColumn);
        PayeeColumn = Col(m.PayeeColumn);
        MemoColumn = Col(m.MemoColumn);
        CategoryColumn = Col(m.CategoryColumn);
        DateFormat = m.DateFormat;
        UpdateDateHint();
    }

    partial void OnDateColumnChanged(ColumnOption? value) => UpdateDateHint();

    private void UpdateDateHint()
    {
        if (_file is null || DateColumn?.Index is not int c) { DateHint = null; return; }
        var candidates = ImportPlanner.CandidateDateFormats(_file.Table.Rows.Select(r => c < r.Count ? r[c] : ""));
        DateHint = candidates.Count == 0 ? "No supported date format matches this column. Check that the right column is chosen."
            : candidates.Any(f => f.StartsWith('d')) && candidates.Any(f => f.StartsWith('M'))
                ? "These dates could be month-first or day-first. Check a date in the sample above and pick the matching format."
                : $"Detected format: {candidates[0]}";
        if (candidates.Count > 0 && !candidates.Contains(DateFormat)) DateFormat = candidates[0];
    }

    private ImportMapping CurrentMapping() => new(DateColumn?.Index ?? -1, AmountMode?.Mode ?? Domain.Import.AmountMode.Signed, AmountColumn?.Index, DebitColumn?.Index,
        CreditColumn?.Index, PayeeColumn?.Index, MemoColumn?.Index, CategoryColumn?.Index, DateFormat);

    [RelayCommand]
    private async Task PreviewAsync()
    {
        Error = null;
        if (_file is null) return;
        if (Account?.Id is not Guid aid) { Error = "Choose the account these transactions belong to."; return; }
        // Statement amounts use the card convention (charges negative); they belong in a credit card account only.
        if (_file.Statement is not null && Account.Type != AccountType.CreditCard) { Error = "A card statement can only be imported into a credit card account."; return; }
        try
        {
            var mapping = CurrentMapping();
            var plan = await Ctx.Import.PlanAsync(aid, _file.Table, mapping);
            Rows = plan.Rows.Select(r => new ImportRowVm(r)).ToList();
            foreach (var r in Rows) r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ImportRowVm.Include)) OnPropertyChanged(nameof(SelectedCount)); };
            OnPropertyChanged(nameof(SelectedCount));
            PreviewSummary = $"{plan.Ready} ready · {plan.Duplicates} already in this account · {plan.PossibleDuplicates} possible duplicate(s) · {plan.Errors} error(s)";
            var last = await Ctx.Import.Store.LastImportOfFileAsync(aid, _file.Sha256);
            AlreadyImportedWarning = last is null ? null : $"This exact file was imported into this account on {last.Value.LocalDateTime:MMM d, yyyy}. Rows already present are skipped.";
            ShowProblemsOnly = false;
            UpdateVisible();
            Step = "preview";
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
    }

    [RelayCommand] private void BackToMapping() => Step = "map";

    [RelayCommand]
    private void IncludeAllReady()
    {
        foreach (var r in Rows.Where(r => r.Row.Status == ImportRowStatus.Ready)) r.Include = true;
    }

    [RelayCommand]
    private async Task CommitAsync()
    {
        Error = null;
        if (_file is null || Account?.Id is not Guid aid) return;
        var count = SelectedCount;
        if (count == 0) { Error = "No rows are selected."; return; }
        var ok = await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Import {count:N0} transaction(s)?",
            $"They'll be added to {Account.Name}. A recovery checkpoint is made first, and you can undo the whole import later from Import history.", "Import"));
        if (!ok) return;
        try
        {
            var mapping = CurrentMapping();
            var result = await Ctx.Import.CommitAsync(aid, _file, mapping, Rows.Select(r => r.ToReviewed()).ToList());
            await Ctx.Settings.SetAsync(MappingKey(aid, _file.Table.Headers), ImportService.SerializeMapping(mapping));
            Ctx.Host.Log.Info("import.committed", ("count", result.Imported), ("skipped", result.SkippedDuplicates));
            Ctx.NotifyDataChanged();
            StartOver();
            Tab = "history";
            await RefreshAsync();
            Ctx.Main.ShowToast($"Imported {result.Imported:N0} transaction(s).", "View", () => { Shell.Navigate("transactions", new TransactionsNavigation { ImportBatchId = result.Batch.Id }); return Task.CompletedTask; });
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
        catch (Exception ex)
        {
            Ctx.Host.Log.Error("import.commit.failed", ex);
            Error = "The import failed and nothing was added. Details were written to the diagnostic log.";
        }
    }

    [RelayCommand]
    private void ViewBatch(ImportBatchVm b) => Shell.Navigate("transactions", new TransactionsNavigation { ImportBatchId = b.B.Id });

    [RelayCommand]
    private async Task UndoBatchAsync(ImportBatchVm b)
    {
        var edited = b.B.EditedRows > 0 ? $" {b.B.EditedRows} of them were edited after import; those edits are removed too." : "";
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog("Undo this import?",
                $"The {b.B.ActiveRows} transaction(s) still present from {b.B.FileName} are removed from {b.B.AccountName}.{edited} Transactions you entered yourself are not affected.",
                "Undo import", destructive: true)))
            return;
        try
        {
            var n = await Ctx.Import.RollbackAsync(b.B.Id);
            Ctx.NotifyDataChanged();
            Ctx.Main.ShowToast($"Import undone: {n} transaction(s) removed.");
            await RefreshAsync();
        }
        catch (ValidationException ex) { Ctx.Main.ShowToast(string.Join(" ", ex.Errors)); }
    }

    [RelayCommand]
    private async Task ExportTransactionsAsync(string format)
    {
        var fmt = Enum.Parse<ExportFormat>(format, ignoreCase: true);
        var (from, to) = ExportPeriod.Range(WorkspaceContext.Today);
        var request = new ReportRequest(ReportKind.Register, Ctx.Scope, Ctx.ScopeNames, from ?? new DateOnly(1900, 1, 1), to ?? new DateOnly(2200, 12, 31), Ctx.CashFlowOptions,
            ExportAccount?.Id is Guid id ? [id] : null);
        ExportStatus = await Reports.ReportsViewModel.ExportAsync(Ctx, request, fmt, "transactions");
    }
}
