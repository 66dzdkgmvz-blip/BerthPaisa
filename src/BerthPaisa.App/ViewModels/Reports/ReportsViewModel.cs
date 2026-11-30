// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Reports;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Infrastructure.Export;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Reports;

public sealed record ReportCellVm(string Text, bool IsNumber, bool IsNegative);

public sealed record ReportRowVm(IReadOnlyList<ReportCellVm> Cells, bool IsTotal);

public sealed record ReportSectionVm(string? Title, IReadOnlyList<ReportCellVm> Header, IReadOnlyList<ReportRowVm> Rows, int ColumnCount, bool Truncated)
{
    public bool HasTitle => Title is not null;
    public bool IsEmpty => Rows.Count == 0;
}

public sealed record ReportKindOption(ReportKind Kind, string Name, string Description);

public sealed partial class TaxTagRowVm : ObservableObject
{
    private readonly Func<TaxTagRowVm, Task> _save;
    private bool _loaded;

    public TaxTagRowVm(Category c, string label, Func<TaxTagRowVm, Task> save)
    {
        Category = c;
        Label = label;
        _save = save;
        Tag = Options.FirstOrDefault(o => o.Tag == c.TaxTag) ?? Options[0];
        _loaded = true;
    }

    public Category Category { get; private set; }
    public string Label { get; }
    public static IReadOnlyList<TaxTagOption> Options { get; } = [new(null, "Not tax-related"), .. TaxTags.All.Select(t => new TaxTagOption(t.Tag, t.Name))];
    public IReadOnlyList<TaxTagOption> Choices => Options;
    [ObservableProperty] public partial TaxTagOption Tag { get; set; }

    partial void OnTagChanged(TaxTagOption value)
    {
        if (!_loaded) return;
        Category = Category with { TaxTag = value.Tag };
        _ = _save(this);
    }
}

public sealed record TaxTagOption(string? Tag, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Reports with on-screen tables and charts, and CSV/XLSX/PDF export of exactly what is shown.</summary>
public sealed partial class ReportsViewModel : WorkspacePageViewModel
{
    private const int ScreenRowLimit = 500;
    private Report? _report;
    private bool _ready;

    public ReportsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell)
    {
        Kind = Kinds[0];
        Period = PeriodOption.All[3];
        TaxYear = (WorkspaceContext.Today.Month <= 4 ? WorkspaceContext.Today.Year - 1 : WorkspaceContext.Today.Year).ToString(CultureInfo.InvariantCulture);
        _ = RefreshAsync();
    }

    public override string Title => "Reports";

    public IReadOnlyList<ReportKindOption> Kinds { get; } =
    [
        new(ReportKind.SpendingByCategory, "Spending by category", "Where money went, by category."),
        new(ReportKind.MonthlySummary, "Income & spending", "Income, spending and savings rate per month."),
        new(ReportKind.NetWorthByMonth, "Net worth", "Assets, liabilities and net worth at each month end."),
        new(ReportKind.Register, "Transaction register", "Every transaction in the period, for your records or an accountant."),
        new(ReportKind.TaxSummary, "Tax summary", "Totals to help you gather tax documents. Not tax advice."),
    ];
    public PeriodOption[] Periods { get; } = [.. PeriodOption.All.Where(p => p.Key != "all"), new("custom", "Custom range")];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTax), nameof(IsRegister), nameof(UsesPeriod))] public partial ReportKindOption Kind { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCustom))] public partial PeriodOption Period { get; set; }
    [ObservableProperty] public partial DateTime? CustomFrom { get; set; } = new DateTime(DateTime.Today.Year, 1, 1);
    [ObservableProperty] public partial DateTime? CustomTo { get; set; } = DateTime.Today;
    [ObservableProperty] public partial string TaxYear { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AccountOption> Accounts { get; set; } = [];
    [ObservableProperty] public partial AccountOption? Account { get; set; }
    public bool IsTax => Kind.Kind == ReportKind.TaxSummary;
    public bool IsRegister => Kind.Kind == ReportKind.Register;
    public bool UsesPeriod => !IsTax;
    public bool IsCustom => Period.Key == "custom";

    [ObservableProperty] public partial string? ReportTitle { get; set; }
    [ObservableProperty] public partial string? ReportCaption { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ReportSectionVm> Sections { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Notes { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LineSeries> LineChart { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<BarGroup> BarChart { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> BarNames { get; set; } = [];
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? ExportStatus { get; set; }
    [ObservableProperty] public partial bool ShowTaxCategories { get; set; }
    [ObservableProperty] public partial IReadOnlyList<TaxTagRowVm> TaxCategories { get; set; } = [];
    public bool HasReport => _report is not null;
    public bool HasLineChart => LineChart.Count > 0;
    public bool HasBarChart => BarChart.Count > 0;

    partial void OnKindChanged(ReportKindOption value) { if (_ready) _ = RunAsync(); }
    partial void OnPeriodChanged(PeriodOption value) { if (_ready && value.Key != "custom") _ = RunAsync(); }

    protected override async Task LoadAsync()
    {
        Accounts = [AccountOption.AllAccounts, .. (await Ctx.Store.AccountsAsync(Ctx.Scope, includeArchived: true)).Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type))];
        Account = Accounts.FirstOrDefault(a => a.Id == Account?.Id) ?? Accounts[0];
        _ready = true;
        await RunAsync();
    }

    private ReportRequest? BuildRequest()
    {
        Error = null;
        DateOnly from, to;
        int? year = null;
        if (IsTax)
        {
            if (!int.TryParse(TaxYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) || y is < 1900 or > 2200) { Error = "Enter a four-digit tax year."; return null; }
            year = y;
            from = new DateOnly(y, 1, 1);
            to = new DateOnly(y, 12, 31);
        }
        else if (IsCustom)
        {
            if (CustomFrom is null || CustomTo is null) { Error = "Choose both dates."; return null; }
            from = DateOnly.FromDateTime(CustomFrom.Value);
            to = DateOnly.FromDateTime(CustomTo.Value);
        }
        else
        {
            var (f, t) = Period.Range(WorkspaceContext.Today);
            from = f ?? new DateOnly(WorkspaceContext.Today.Year, 1, 1);
            to = t ?? WorkspaceContext.Today;
        }
        if (Kind.Kind == ReportKind.NetWorthByMonth && to > WorkspaceContext.Today) to = WorkspaceContext.Today;
        return new ReportRequest(Kind.Kind, Ctx.Scope, Ctx.ScopeNames, from, to, Ctx.CashFlowOptions, IsRegister && Account?.Id is Guid id ? [id] : null, year);
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        var req = BuildRequest();
        if (req is null) return;
        try
        {
            _report = await Ctx.Reports.BuildAsync(req);
            Show(_report);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); _report = null; Sections = []; }
        OnPropertyChanged(nameof(HasReport));
    }

    private void Show(Report r)
    {
        ReportTitle = r.Title;
        ReportCaption = $"{r.ScopeLabel} · {r.PeriodLabel}";
        Notes = r.Notes;
        Sections = r.Sections.Select(s => new ReportSectionVm(s.Title,
            s.Columns.Select(c => new ReportCellVm(c.Header, c.Kind != ColumnKind.Text, false)).ToList(),
            s.Rows.Take(ScreenRowLimit).Select(row => new ReportRowVm(Cells(row, s.Columns), false))
                .Concat(s.Totals is null ? [] : [new ReportRowVm(Cells(s.Totals, s.Columns), true)]).ToList(),
            s.Columns.Count, s.Rows.Count > ScreenRowLimit)).ToList();
        LineChart = [];
        BarChart = [];
        if (r.Title == "Net worth by month" && r.Sections[0].Rows.Count > 0)
        {
            var rows = r.Sections[0].Rows;
            LineChart =
            [
                new LineSeries("Net worth", rows.Select(x => new ChartPoint((DateOnly)x[0]!, (decimal)x[3]!)).ToList(), "Bp.Accent", Fill: true),
                new LineSeries("Liabilities", rows.Select(x => new ChartPoint((DateOnly)x[0]!, (decimal)x[2]!)).ToList(), "Bp.Liability"),
            ];
        }
        else if (r.Title == "Income & spending by month" && r.Sections[0].Rows.Count > 0)
        {
            BarNames = ["Income", Ctx.CashFlowOptions.PersonalSpendingExcludesOthersShare ? "Personal spending" : "Gross spending"];
            var col = Ctx.CashFlowOptions.PersonalSpendingExcludesOthersShare ? 3 : 2;
            BarChart = r.Sections[0].Rows.TakeLast(24).Select(x => new BarGroup((string)x[0]!, [(decimal)x[1]!, (decimal)x[col]!])).ToList();
        }
        OnPropertyChanged(nameof(HasLineChart));
        OnPropertyChanged(nameof(HasBarChart));
    }

    private static IReadOnlyList<ReportCellVm> Cells(IReadOnlyList<object?> row, IReadOnlyList<ReportColumn> cols) =>
        row.Select((v, i) => v switch
        {
            null => new ReportCellVm("", false, false),
            decimal d when cols[i].Kind == ColumnKind.Percent => new ReportCellVm(MoneyMath.FormatPercent(d, 1), true, d < 0),
            decimal d => new ReportCellVm(MoneyMath.Format(d), true, d < 0),
            DateOnly d => new ReportCellVm(d.ToString("MMM d, yyyy", CultureInfo.CurrentCulture), false, false),
            _ => new ReportCellVm(v.ToString() ?? "", false, false),
        }).ToList();

    [RelayCommand]
    private async Task ExportAsync(string format)
    {
        var req = BuildRequest();
        if (req is null) return;
        ExportStatus = await ExportAsync(Ctx, req, Enum.Parse<ExportFormat>(format, ignoreCase: true), Kind.Kind.ToString().ToLowerInvariant());
    }

    /// <summary>
    /// Shared export flow (threat model T12): build the report for the current scope, show exactly which profiles and how many rows
    /// will be written, ask for a destination through the OS picker, then write atomically. Returns a status line for the page.
    /// </summary>
    internal static async Task<string?> ExportAsync(WorkspaceContext ctx, ReportRequest req, ExportFormat fmt, string slug)
    {
        Report report;
        try { report = await ctx.Reports.BuildAsync(req); }
        catch (ValidationException ex) { return string.Join(" ", ex.Errors); }
        var ok = await ctx.Main.ShowDialogAsync(new ConfirmDialog($"Export {report.Title.ToLowerInvariant()}?",
            $"Includes: {report.ScopeLabel} · {report.PeriodLabel} · {report.RowCount:N0} row(s). The file is not encrypted: store it somewhere safe and delete it when you no longer need it.",
            "Choose where to save"));
        if (!ok) return null;
        var ext = ReportExporter.Extension(fmt);
        var path = await ctx.Main.Desktop.PickSaveFileAsync("Save report", $"BerthPaisa-{slug}-{DateTime.Today:yyyy-MM-dd}{ext}",
            new FileType(fmt.ToString().ToUpperInvariant(), "*" + ext));
        if (path is null) return null;
        try
        {
            await Task.Run(() => ReportExporter.Export(report, fmt, path));
            ctx.Host.Log.Info("export.written", ("format", fmt.ToString()), ("count", report.RowCount));
            ctx.Main.ShowToast($"Saved {Path.GetFileName(path)}.");
            return $"Saved {report.RowCount:N0} row(s) to {Path.GetFileName(path)}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Host.Log.Error("export.failed", ex);
            return "The file couldn't be saved there. Choose another folder.";
        }
    }

    [RelayCommand]
    private async Task ToggleTaxCategoriesAsync()
    {
        ShowTaxCategories = !ShowTaxCategories;
        if (!ShowTaxCategories) return;
        var cats = await Ctx.Store.CategoriesAsync(Ctx.Scope);
        var byId = cats.ToDictionary(c => c.Id);
        TaxCategories = cats.Where(c => c.Kind == CategoryKind.Expense)
            .Select(c => new TaxTagRowVm(c, (c.ParentId is Guid p && byId.TryGetValue(p, out var parent) ? $"{parent.Name} › {c.Name}" : c.Name) + (Ctx.IsOverview ? $" ({Ctx.ProfileName(c.ProfileId)})" : ""), SaveTagAsync))
            .OrderBy(r => r.Label).ToList();
    }

    private async Task SaveTagAsync(TaxTagRowVm row)
    {
        await Ctx.Store.UpdateCategoryAsync(row.Category);
        await RunAsync();
    }
}
