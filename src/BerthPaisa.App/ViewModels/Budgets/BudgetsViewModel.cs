// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.ObjectModel;
using System.Globalization;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Domain.Planning;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Budgets;

public sealed record BudgetLineVm(Guid CategoryId, string Name, BudgetLineResult R)
{
    public decimal Spent => R.Spent;
    public decimal Available => R.Available;
    public decimal Remaining => R.Remaining;
    public double Fraction => (double)Math.Min(1.2m, R.PercentUsed);
    public bool IsOver => R.Status == BudgetStatus.Over;
    public bool IsWarning => R.Status == BudgetStatus.Warning;
    public string StatusText => R.Status switch
    {
        BudgetStatus.Over => $"Over by {MoneyMath.Format(-R.Remaining)}",
        BudgetStatus.Warning => R.Projected > R.Available ? $"On pace for {MoneyMath.Format(R.Projected)}" : $"{MoneyMath.FormatPercent(R.PercentUsed, 0)} used",
        _ => $"{MoneyMath.Format(R.Remaining)} left",
    };
    public string Carried => R.Carried == 0 ? "" : R.Carried > 0 ? $"+{MoneyMath.Format(R.Carried)} carried over" : $"{MoneyMath.Format(R.Carried)} carried over";
}

public sealed partial class BudgetsViewModel : WorkspacePageViewModel
{
    public BudgetsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Budgets";

    [ObservableProperty] public partial IReadOnlyList<Budget> Budgets { get; set; } = [];
    [ObservableProperty] public partial Budget? Selected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<BudgetLineVm> Lines { get; set; } = [];
    [ObservableProperty] public partial string PeriodLabel { get; set; } = "";
    [ObservableProperty] public partial decimal TotalLimit { get; set; }
    [ObservableProperty] public partial decimal TotalSpent { get; set; }
    [ObservableProperty] public partial decimal TotalRemaining { get; set; }
    [ObservableProperty] public partial double ElapsedFraction { get; set; }
    [ObservableProperty] public partial decimal Unbudgeted { get; set; }
    [ObservableProperty] public partial IReadOnlyList<BarGroup> Trend { get; set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    [ObservableProperty] public partial bool OverviewMode { get; set; }

    private bool _selecting;

    partial void OnSelectedChanged(Budget? value)
    {
        if (!_selecting && value is not null) _ = EvaluateAsync(value);
    }

    protected override async Task LoadAsync()
    {
        OverviewMode = Ctx.IsOverview;
        var list = await Ctx.PlanningStore.BudgetsAsync(Ctx.Scope);
        _selecting = true;
        Budgets = list;
        Selected = list.FirstOrDefault(b => b.Id == Selected?.Id) ?? list.FirstOrDefault();
        _selecting = false;
        IsEmpty = list.Count == 0;
        if (Selected is not null) await EvaluateAsync(Selected);
        else { Lines = []; Trend = []; }
    }

    private async Task EvaluateAsync(Budget b)
    {
        var v = await Ctx.Planning.EvaluateBudgetAsync(b, Ctx.CashFlowOptions);
        Lines = v.Result.Lines.Select(l => new BudgetLineVm(l.CategoryId, v.CategoryNames.GetValueOrDefault(l.CategoryId, "Category"), l))
            .OrderByDescending(l => l.R.Status).ThenByDescending(l => l.R.PercentUsed).ToList();
        PeriodLabel = $"{v.Result.From:MMM d} – {v.Result.To:MMM d, yyyy}";
        TotalLimit = v.Result.TotalLimit;
        TotalSpent = v.Result.TotalSpent;
        TotalRemaining = v.Result.TotalRemaining;
        ElapsedFraction = (double)v.Result.ElapsedFraction;
        Unbudgeted = v.UnbudgetedSpending;

        // Trend: budgeted categories' spending in the last 6 periods versus the current total limit.
        var groups = new List<BarGroup>();
        var from = v.Result.From;
        var periods = new List<(DateOnly F, DateOnly T)>();
        for (var i = 0; i < 6; i++)
        {
            var p = i == 0 ? (v.Result.From, v.Result.To) : BudgetMath.Previous(b.Period, b.StartDate, periods[^1].F);
            periods.Add(p);
        }
        periods.Reverse();
        var cats = (await Ctx.Store.CategoriesAsync(ProfileScope.Single(b.ProfileId), true)).ToDictionary(c => c.Id);
        var budgeted = b.Lines.Select(l => l.CategoryId).ToHashSet();
        foreach (var (f, t) in periods)
        {
            var usage = await Ctx.Store.SpendingByCategoryAsync(ProfileScope.Single(b.ProfileId), f, t, Ctx.CashFlowOptions.PersonalSpendingExcludesOthersShare);
            var spent = usage.Where(u => budgeted.Contains(u.CategoryId) || (cats.TryGetValue(u.CategoryId, out var c) && c.ParentId is Guid p && budgeted.Contains(p))).Sum(u => u.Amount);
            groups.Add(new BarGroup(b.Period is BudgetPeriod.Monthly or BudgetPeriod.Quarterly or BudgetPeriod.Yearly ? f.ToString("MMM", CultureInfo.CurrentCulture) : f.ToString("M/d", CultureInfo.CurrentCulture),
                [spent, b.Lines.Sum(l => l.Limit)]));
        }
        Trend = groups;
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        if (Ctx.IsOverview) { Ctx.Main.ShowToast("Budgets belong to a profile. Choose a profile in the top bar first."); return; }
        var dlg = await BudgetEditorDialog.CreateAsync(Ctx, null);
        if (await Ctx.Main.ShowDialogAsync(dlg)) { await RefreshAsync(); Ctx.NotifyDataChanged(); }
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        if (Selected is null) return;
        var dlg = await BudgetEditorDialog.CreateAsync(Ctx, Selected);
        if (await Ctx.Main.ShowDialogAsync(dlg)) { await RefreshAsync(); Ctx.NotifyDataChanged(); }
    }

    [RelayCommand]
    private async Task ArchiveAsync()
    {
        if (Selected is null) return;
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Archive {Selected.Name}?", "The budget is hidden. Transactions and categories are not affected.", "Archive"))) return;
        await Ctx.PlanningStore.ArchiveBudgetAsync(Selected.Id);
        await RefreshAsync();
    }

    [RelayCommand]
    private void ShowTransactions(BudgetLineVm line) => Shell.Navigate("transactions", new TransactionsNavigation { CategoryId = line.CategoryId });
}

public sealed partial class BudgetLineEditVm : ObservableObject
{
    public BudgetLineEditVm(IReadOnlyList<CategoryOption> categories, CategoryOption category, string limit, decimal average)
    {
        Categories = categories;
        Category = category;
        Limit = limit;
        Average = average;
    }

    public IReadOnlyList<CategoryOption> Categories { get; }
    [ObservableProperty] public partial CategoryOption Category { get; set; }
    [ObservableProperty] public partial string Limit { get; set; }
    public decimal Average { get; set; }
    public string AverageText => Average > 0 ? $"avg {MoneyMath.Format(Average, whole: true)}/mo" : "";
}

public sealed partial class BudgetEditorDialog : DialogViewModel
{
    private readonly WorkspaceContext _ctx;
    private readonly Budget? _existing;
    private Dictionary<Guid, decimal> _averages = new();

    private BudgetEditorDialog(WorkspaceContext ctx, Budget? existing, IReadOnlyList<CategoryOption> categories)
    {
        _ctx = ctx;
        _existing = existing;
        Categories = categories;
        Name = existing?.Name ?? "Monthly budget";
        Period = existing?.Period ?? BudgetPeriod.Monthly;
        StartDate = (existing?.StartDate ?? new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1)).ToDateTime(TimeOnly.MinValue);
        Rollover = existing?.Rollover ?? false;
    }

    public static async Task<BudgetEditorDialog> CreateAsync(WorkspaceContext ctx, Budget? existing)
    {
        var profileId = existing?.ProfileId ?? ctx.WriteProfile.Id;
        var cats = (await ctx.Store.CategoriesAsync(ProfileScope.Single(profileId))).Where(c => c.Kind == CategoryKind.Expense).ToList();
        var options = CategoryOption.Build(cats, includeNone: false);
        var dlg = new BudgetEditorDialog(ctx, existing, options);
        await dlg.LoadAveragesAsync(profileId, cats);
        if (existing is not null)
            foreach (var l in existing.Lines)
                dlg.Lines.Add(new BudgetLineEditVm(options, options.FirstOrDefault(o => o.Id == l.CategoryId) ?? options[0], l.Limit.ToString("0.00", CultureInfo.InvariantCulture), dlg._averages.GetValueOrDefault(l.CategoryId)));
        return dlg;
    }

    private async Task LoadAveragesAsync(Guid profileId, IReadOnlyList<Category> cats)
    {
        var t = DateTime.Today;
        var end = new DateOnly(t.Year, t.Month, 1).AddDays(-1);
        var start = new DateOnly(end.Year, end.Month, 1).AddMonths(-2);
        var usage = await _ctx.Store.SpendingByCategoryAsync(ProfileScope.Single(profileId), start, end, _ctx.CashFlowOptions.PersonalSpendingExcludesOthersShare);
        var parent = cats.ToDictionary(c => c.Id, c => c.ParentId);
        foreach (var u in usage)
        {
            if (u.CategoryId == Guid.Empty) continue;
            _averages[u.CategoryId] = _averages.GetValueOrDefault(u.CategoryId) + u.Amount / 3m;
            if (parent.TryGetValue(u.CategoryId, out var p) && p is Guid pid) _averages[pid] = _averages.GetValueOrDefault(pid) + u.Amount / 3m;
        }
        foreach (var k in _averages.Keys.ToList()) _averages[k] = MoneyMath.Round(_averages[k]);
    }

    public override string Title => _existing is null ? "New budget" : "Edit budget";
    public override double DialogWidth => 600;
    public IReadOnlyList<CategoryOption> Categories { get; }
    public BudgetPeriod[] Periods { get; } = Enum.GetValues<BudgetPeriod>();
    public ObservableCollection<BudgetLineEditVm> Lines { get; } = [];

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial BudgetPeriod Period { get; set; }
    [ObservableProperty] public partial DateTime? StartDate { get; set; }
    [ObservableProperty] public partial bool Rollover { get; set; }

    [RelayCommand]
    private void AddLine()
    {
        var used = Lines.Select(l => l.Category.Id).ToHashSet();
        var next = Categories.FirstOrDefault(c => !c.IsChild && !used.Contains(c.Id)) ?? Categories[0];
        Lines.Add(new BudgetLineEditVm(Categories, next, "0.00", _averages.GetValueOrDefault(next.Id!.Value)));
    }

    [RelayCommand] private void RemoveLine(BudgetLineEditVm line) => Lines.Remove(line);

    /// <summary>Fills limits from the last 3 months' average for top-level spending categories (rounded up to $10).</summary>
    [RelayCommand]
    private void SuggestFromHistory()
    {
        var top = Categories.Where(c => !c.IsChild && _averages.GetValueOrDefault(c.Id!.Value) > 0).ToList();
        if (top.Count == 0) { Error = "There isn't enough spending history yet to suggest limits."; return; }
        Lines.Clear();
        foreach (var c in top.OrderByDescending(c => _averages[c.Id!.Value]))
        {
            var avg = _averages[c.Id!.Value];
            Lines.Add(new BudgetLineEditVm(Categories, c, (Math.Ceiling(avg / 10m) * 10m).ToString("0.00", CultureInfo.InvariantCulture), avg));
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        var lines = new List<BudgetLine>();
        foreach (var l in Lines)
        {
            var v = MoneyMath.ParseUserAmount(l.Limit);
            if (v is null or < 0) { Error = $"Enter a limit for {l.Category.Name}."; return; }
            lines.Add(new BudgetLine(l.Category.Id!.Value, v.Value));
        }
        var b = new Budget(_existing?.Id ?? Guid.CreateVersion7(), _existing?.ProfileId ?? _ctx.WriteProfile.Id, Name, Period,
            DateOnly.FromDateTime(StartDate ?? DateTime.Today), Rollover, lines);
        var errors = PlanningService.ValidateBudget(b);
        if (errors.Count > 0) { Error = string.Join(" ", errors); return; }
        await _ctx.PlanningStore.SaveBudgetAsync(b);
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}
