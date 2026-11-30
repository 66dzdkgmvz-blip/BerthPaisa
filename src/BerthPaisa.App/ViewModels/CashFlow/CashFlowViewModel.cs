// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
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

namespace BerthPaisa.App.ViewModels.CashFlow;

public sealed record OccurrenceVm(Occurrence O, string AccountName)
{
    public string Date => Fmt.Date(O.DueDate);
    public string Name => O.Schedule.Name;
    public decimal Amount => O.Schedule.SignedAmount;
    public bool IsInflow => Amount > 0;
    public bool IsEstimate => O.Schedule.AmountIsEstimate;
    public bool IsOverdue => O.State == OccurrenceState.Overdue;
    public bool IsDone => O.State is OccurrenceState.Matched or OccurrenceState.Skipped;
    public bool IsOpen => !IsDone;
    public string StateLabel => O.State switch
    {
        OccurrenceState.Matched => O.AutoMatched ? "Paid (matched automatically)" : "Paid",
        OccurrenceState.Skipped => "Skipped",
        OccurrenceState.Overdue => "Overdue",
        _ => O.DueDate == WorkspaceContext.Today ? "Due today" : $"In {O.DueDate.DayNumber - WorkspaceContext.Today.DayNumber} days",
    };
    public string KindLabel => O.Schedule.Kind switch
    {
        ScheduleKind.DebtPayment => "Debt payment",
        ScheduleKind.Savings => "Savings",
        _ => O.Schedule.Kind.ToString(),
    } + (O.Schedule.IsEssential ? " · essential" : "");
}

public sealed record ScheduleVm(Schedule S, string AccountName, string? ToAccountName, decimal MonthlyEquivalent)
{
    public string Name => S.Name;
    public string Rule => S.Rule.Describe();
    public string Accounts => ToAccountName is null ? AccountName : $"{AccountName} → {ToAccountName}";
    public decimal Amount => S.SignedAmount;
    public bool IsInflow => Amount > 0;
    public string Kind => S.Kind.ToString() + (S.IsEssential ? " · essential" : "") + (S.AmountIsEstimate ? " · estimate" : "");
    public string? Next => S.Rule.Next(WorkspaceContext.Today) is DateOnly d ? $"Next {Fmt.Date(d)}" : "No future dates";
}

public sealed record SafeLineVm(string Label, decimal Amount, string Explanation, IReadOnlyList<string> Items)
{
    public bool HasItems => Items.Count > 0;
    public bool IsNegative => Amount < 0;
}

public sealed partial class CashFlowViewModel : WorkspacePageViewModel
{
    public CashFlowViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Bills & Cash Flow";

    // Safe to spend
    [ObservableProperty] public partial decimal SafeHeadline { get; set; }
    [ObservableProperty] public partial decimal CashAvailable { get; set; }
    [ObservableProperty] public partial decimal SafeCashBased { get; set; }
    [ObservableProperty] public partial decimal? SafeBudgetLimited { get; set; }
    [ObservableProperty] public partial decimal PerDay { get; set; }
    [ObservableProperty] public partial string SafePeriod { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SafeLineVm> SafeLines { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Assumptions { get; set; } = [];
    [ObservableProperty] public partial bool ShowBreakdown { get; set; }
    [ObservableProperty] public partial string BufferText { get; set; } = "";

    // Forecast
    [ObservableProperty] public partial int Horizon { get; set; } = 60;
    [ObservableProperty] public partial IReadOnlyList<LineSeries> ForecastSeries { get; set; } = [];
    [ObservableProperty] public partial decimal Threshold { get; set; }
    [ObservableProperty] public partial string? LowBalanceWarning { get; set; }
    [ObservableProperty] public partial decimal ForecastEnd { get; set; }
    [ObservableProperty] public partial decimal ForecastLow { get; set; }
    [ObservableProperty] public partial string ForecastLowDate { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<BarGroup> MonthlyFlow { get; set; } = [];

    // Lists
    [ObservableProperty] public partial IReadOnlyList<OccurrenceVm> Upcoming { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ScheduleVm> Schedules { get; set; } = [];
    [ObservableProperty] public partial decimal MonthlyBills { get; set; }
    [ObservableProperty] public partial decimal MonthlyIncome { get; set; }
    [ObservableProperty] public partial bool HasSchedules { get; set; }

    // What-if
    [ObservableProperty] public partial ScheduleVm? WhatIfSchedule { get; set; }
    [ObservableProperty] public partial string WhatIfShiftDays { get; set; } = "0";
    [ObservableProperty] public partial string WhatIfAmount { get; set; } = "";
    [ObservableProperty] public partial string WhatIfExtraSavings { get; set; } = "0";
    [ObservableProperty] public partial string? WhatIfResult { get; set; }

    public int[] Horizons { get; } = [30, 60, 90, 180];
    partial void OnHorizonChanged(int value) => _ = LoadForecastAsync();

    protected override async Task LoadAsync()
    {
        var s = Ctx.Current;
        Threshold = s.LowBalanceThreshold;
        BufferText = s.SafeToSpendBuffer.ToString("0.00", CultureInfo.InvariantCulture);
        var sts = await Ctx.Planning.SafeToSpendAsync(Ctx.Scope, s, s.SafeToSpendBuffer, Ctx.CashFlowOptions);
        SafeHeadline = sts.Headline;
        CashAvailable = sts.CashAvailable;
        SafeCashBased = sts.SafeToSpend;
        SafeBudgetLimited = sts.BudgetLimited;
        PerDay = sts.PerDay;
        SafePeriod = sts.Assumptions.FirstOrDefault() ?? "";
        SafeLines = sts.Lines.Select(l => new SafeLineVm(l.Label, l.Amount, l.Explanation, l.Items)).ToList();
        Assumptions = sts.Assumptions;

        var accounts = (await Ctx.Store.AccountsAsync(Ctx.Scope, includeArchived: true)).ToDictionary(a => a.Id, a => a.Name);
        var schedules = await Ctx.PlanningStore.SchedulesAsync(Ctx.Scope, includeInactive: true);
        Schedules = schedules.Select(x => new ScheduleVm(x, accounts.GetValueOrDefault(x.AccountId, "?"), x.ToAccountId is Guid t ? accounts.GetValueOrDefault(t, "?") : null,
            MoneyMath.Round(x.Amount * x.Rule.PerMonth))).ToList();
        HasSchedules = schedules.Count > 0;
        MonthlyIncome = Schedules.Where(x => x.S.Kind == ScheduleKind.Income && x.S.IsActive).Sum(x => x.MonthlyEquivalent);
        MonthlyBills = Schedules.Where(x => x.S.Kind != ScheduleKind.Income && x.S.IsActive).Sum(x => x.MonthlyEquivalent);
        WhatIfSchedule = Schedules.FirstOrDefault(x => x.S.Id == WhatIfSchedule?.S.Id) ?? Schedules.FirstOrDefault(x => x.S.IsOutflow);

        var t0 = WorkspaceContext.Today;
        var occ = await Ctx.Planning.OccurrencesAsync(Ctx.Scope, t0.AddDays(-14), t0.AddDays(30));
        Upcoming = occ.Where(o => o.DueDate >= t0 || o.State == OccurrenceState.Overdue)
            .Select(o => new OccurrenceVm(o, accounts.GetValueOrDefault(o.Schedule.AccountId, "?"))).ToList();

        var end = new DateOnly(t0.Year, t0.Month, 1).AddMonths(1).AddDays(-1);
        var months = await Ctx.Ledger.MonthlyCashFlowAsync(Ctx.Scope, new DateOnly(t0.Year, t0.Month, 1).AddMonths(-5), end, Ctx.CashFlowOptions);
        MonthlyFlow = Enumerable.Range(0, 6).Select(i =>
        {
            var m = new DateOnly(t0.Year, t0.Month, 1).AddMonths(i - 5);
            var f = months.FirstOrDefault(x => x.Year == m.Year && x.Month == m.Month)?.Summary;
            var spend = f is null ? 0 : Ctx.CashFlowOptions.PersonalSpendingExcludesOthersShare ? f.PersonalSpending : f.GrossSpending;
            return new BarGroup(m.ToString("MMM", CultureInfo.CurrentCulture), [f?.Income ?? 0, spend]);
        }).ToList();

        await LoadForecastAsync();
    }

    private async Task LoadForecastAsync()
    {
        try
        {
            var f = await Ctx.Planning.ForecastAsync(Ctx.Scope, Horizon, Ctx.Current.LowBalanceThreshold);
            ForecastSeries = [new LineSeries("Projected cash", f.Combined.Select(p => new ChartPoint(p.Date, p.Balance)).ToList(), "Bp.Projection", Dashed: true, Fill: true)];
            ForecastEnd = f.EndBalance;
            ForecastLow = f.LowestBalance;
            ForecastLowDate = Fmt.Date(f.LowestDate);
            LowBalanceWarning = f.FirstBelowThreshold is DateOnly d
                ? $"Projected to fall below {MoneyMath.Format(f.Threshold)} on {Fmt.DateLong(d)} (lowest {MoneyMath.Format(f.LowestBalance)} on {Fmt.Date(f.LowestDate)})."
                : null;
        }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand] private void ToggleBreakdown() => ShowBreakdown = !ShowBreakdown;

    [RelayCommand]
    private async Task SaveBufferAsync()
    {
        var v = MoneyMath.ParseUserAmount(BufferText);
        if (v is null or < 0) { Ctx.Main.ShowToast("Enter a buffer of zero or more."); return; }
        await Ctx.UpdateSettingsAsync(s => s with { SafeToSpendBuffer = v.Value });
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task AddScheduleAsync()
    {
        if (Ctx.IsOverview) { Ctx.Main.ShowToast("Scheduled items belong to a profile. Choose a profile in the top bar first."); return; }
        var dlg = await ScheduleEditorDialog.CreateAsync(Ctx, null);
        if (dlg is null) return;
        if (await Ctx.Main.ShowDialogAsync(dlg)) { await RefreshAsync(); Ctx.NotifyDataChanged(); }
    }

    [RelayCommand]
    private async Task EditScheduleAsync(ScheduleVm s)
    {
        var dlg = await ScheduleEditorDialog.CreateAsync(Ctx, s.S);
        if (dlg is null) return;
        if (await Ctx.Main.ShowDialogAsync(dlg)) { await RefreshAsync(); Ctx.NotifyDataChanged(); }
    }

    [RelayCommand]
    private async Task DeleteScheduleAsync(ScheduleVm s)
    {
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Delete {s.Name}?",
                "Future occurrences disappear from forecasts and safe-to-spend. Transactions already recorded are not affected.", "Delete", destructive: true)))
            return;
        await Ctx.PlanningStore.DeleteScheduleAsync(s.S.Id);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RecordPaymentAsync(OccurrenceVm o)
    {
        var dlg = new RecordOccurrenceDialog(o);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        try
        {
            await Ctx.Planning.RecordPaymentAsync(o.O, dlg.SelectedDate, dlg.ParsedAmount);
            Ctx.NotifyDataChanged();
            Ctx.Main.ShowToast($"{o.Name} recorded as a transaction and marked paid.");
        }
        catch (ValidationException ex) { Ctx.Main.ShowToast(string.Join(" ", ex.Errors)); }
    }

    [RelayCommand]
    private async Task SkipAsync(OccurrenceVm o)
    {
        await Ctx.PlanningStore.SetResolutionAsync(new OccurrenceResolution(o.O.Schedule.Id, o.O.DueDate, OccurrenceState.Skipped, null));
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task UndoResolutionAsync(OccurrenceVm o)
    {
        if (o.O.AutoMatched) { Ctx.Main.ShowToast("This was matched automatically to a transaction you recorded. Edit or delete that transaction to change it."); return; }
        await Ctx.PlanningStore.ClearResolutionAsync(o.O.Schedule.Id, o.O.DueDate);
        await RefreshAsync();
    }

    /// <summary>What-if: move one scheduled item by N days and/or change its amount, plus an extra monthly savings transfer.</summary>
    [RelayCommand]
    private async Task RunWhatIfAsync()
    {
        if (!int.TryParse(WhatIfShiftDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var shift) || Math.Abs(shift) > 60)
        {
            WhatIfResult = "Enter a shift between −60 and 60 days.";
            return;
        }
        decimal? newAmount = string.IsNullOrWhiteSpace(WhatIfAmount) ? null : MoneyMath.ParseUserAmount(WhatIfAmount);
        var extra = MoneyMath.ParseUserAmount(WhatIfExtraSavings) ?? 0;
        var baseline = await Ctx.Planning.ForecastAsync(Ctx.Scope, Horizon, Ctx.Current.LowBalanceThreshold);
        var target = WhatIfSchedule?.S;
        var pool = await Ctx.Planning.PoolBalancesAsync(Ctx.Scope);
        var firstPool = pool.Keys.FirstOrDefault();
        var modified = await Ctx.Planning.ForecastAsync(Ctx.Scope, Horizon, Ctx.Current.LowBalanceThreshold, list =>
        {
            var l = list.Select(s => target is not null && s.Id == target.Id
                ? s with { Rule = s.Rule with { Anchor = s.Rule.Anchor.AddDays(shift) }, Amount = newAmount is > 0 ? newAmount.Value : s.Amount }
                : s).ToList();
            if (extra > 0 && firstPool != Guid.Empty)
                l.Add(new Schedule(Guid.NewGuid(), Guid.Empty, "What-if savings", ScheduleKind.Bill, firstPool, null, null, extra, false,
                    new RecurrenceRule(Frequency.Monthly, WorkspaceContext.Today.AddDays(1)), false));
            return l;
        });
        ForecastSeries =
        [
            new LineSeries("Current plan", baseline.Combined.Select(p => new ChartPoint(p.Date, p.Balance)).ToList(), "Bp.Projection", Dashed: true),
            new LineSeries("What-if", modified.Combined.Select(p => new ChartPoint(p.Date, p.Balance)).ToList(), "Bp.Chart.2", Dashed: true),
        ];
        var lowDelta = modified.LowestBalance - baseline.LowestBalance;
        WhatIfResult = $"Lowest balance {MoneyMath.Format(modified.LowestBalance)} on {Fmt.Date(modified.LowestDate)} ({MoneyMath.Format(lowDelta, showPlus: true)} vs. current plan). " +
                       $"Balance after {Horizon} days {MoneyMath.Format(modified.EndBalance)} ({MoneyMath.Format(modified.EndBalance - baseline.EndBalance, showPlus: true)}). " +
                       (modified.FirstBelowThreshold is DateOnly d ? $"Falls below your low-balance level on {Fmt.Date(d)}." : "Stays above your low-balance level.") +
                       " Nothing was changed; this is a projection only.";
    }

    [RelayCommand]
    private async Task ResetWhatIfAsync()
    {
        WhatIfResult = null;
        WhatIfShiftDays = "0";
        WhatIfAmount = "";
        WhatIfExtraSavings = "0";
        await LoadForecastAsync();
    }
}

public sealed partial class RecordOccurrenceDialog : DialogViewModel
{
    public RecordOccurrenceDialog(OccurrenceVm o)
    {
        Occurrence = o;
        Date = (o.O.DueDate > WorkspaceContext.Today ? WorkspaceContext.Today : o.O.DueDate).ToDateTime(TimeOnly.MinValue);
        AmountText = o.O.Schedule.Amount.ToString("0.00", CultureInfo.InvariantCulture);
    }

    public OccurrenceVm Occurrence { get; }
    public override string Title => $"Record {Occurrence.Name}";
    public string Explanation => Occurrence.O.Schedule.IsTransferLike
        ? "Creates a transfer between your accounts and marks this occurrence as paid, so it is counted once."
        : "Creates the actual transaction and marks this occurrence as paid, so forecasts and safe-to-spend don't count it again.";
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string AmountText { get; set; }
    public DateOnly SelectedDate => DateOnly.FromDateTime(Date ?? DateTime.Today);
    public decimal ParsedAmount { get; private set; }

    [RelayCommand]
    private void Save()
    {
        var v = MoneyMath.ParseUserAmount(AmountText);
        if (v is null or <= 0) { Error = "Enter the amount actually paid."; return; }
        ParsedAmount = v.Value;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class ScheduleEditorDialog : DialogViewModel
{
    private readonly WorkspaceContext _ctx;
    private readonly Schedule? _existing;

    private ScheduleEditorDialog(WorkspaceContext ctx, Schedule? existing, IReadOnlyList<AccountOption> accounts, IReadOnlyList<CategoryOption> categories)
    {
        _ctx = ctx;
        _existing = existing;
        Accounts = accounts;
        Categories = categories;
        Kinds = Enum.GetValues<ScheduleKind>();
        Frequencies = Enum.GetValues<Frequency>();
        if (existing is null)
        {
            Kind = ScheduleKind.Bill;
            Frequency = Frequency.Monthly;
            Account = accounts.FirstOrDefault(a => a.Type is AccountType.Checking) ?? accounts.FirstOrDefault();
            FirstDate = DateTime.Today;
            Category = CategoryOption.None;
            return;
        }
        Name = existing.Name;
        Kind = existing.Kind;
        Account = accounts.FirstOrDefault(a => a.Id == existing.AccountId);
        ToAccount = accounts.FirstOrDefault(a => a.Id == existing.ToAccountId);
        Category = categories.FirstOrDefault(c => c.Id == existing.CategoryId) ?? CategoryOption.None;
        AmountText = existing.Amount.ToString("0.00", CultureInfo.InvariantCulture);
        IsEstimate = existing.AmountIsEstimate;
        Frequency = existing.Rule.Frequency;
        FirstDate = existing.Rule.Anchor.ToDateTime(TimeOnly.MinValue);
        EndDate = existing.Rule.End?.ToDateTime(TimeOnly.MinValue);
        SecondDay = existing.Rule.SecondDay?.ToString(CultureInfo.InvariantCulture) ?? "0";
        IsEssential = existing.IsEssential;
        IsActive = existing.IsActive;
        Payee = existing.Payee ?? "";
    }

    public static async Task<ScheduleEditorDialog?> CreateAsync(WorkspaceContext ctx, Schedule? existing)
    {
        var pid = existing?.ProfileId ?? ctx.WriteProfile.Id;
        var accounts = await ctx.Store.AccountsAsync(ProfileScope.Single(pid));
        if (accounts.Count == 0)
        {
            ctx.Main.ShowToast("Add an account first.");
            return null;
        }
        var cats = await ctx.Store.CategoriesAsync(ProfileScope.Single(pid));
        return new ScheduleEditorDialog(ctx, existing,
            accounts.Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList(), CategoryOption.Build(cats));
    }

    public override string Title => _existing is null ? "New scheduled item" : "Edit scheduled item";
    public override double DialogWidth => 560;
    public IReadOnlyList<AccountOption> Accounts { get; }
    public IReadOnlyList<CategoryOption> Categories { get; }
    public ScheduleKind[] Kinds { get; }
    public Frequency[] Frequencies { get; }

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTransferLike), nameof(ShowCategory), nameof(AccountLabel))] public partial ScheduleKind Kind { get; set; }
    [ObservableProperty] public partial AccountOption? Account { get; set; }
    [ObservableProperty] public partial AccountOption? ToAccount { get; set; }
    [ObservableProperty] public partial CategoryOption Category { get; set; }
    [ObservableProperty] public partial string AmountText { get; set; } = "";
    [ObservableProperty] public partial bool IsEstimate { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSemiMonthly))] public partial Frequency Frequency { get; set; }
    [ObservableProperty] public partial DateTime? FirstDate { get; set; }
    [ObservableProperty] public partial DateTime? EndDate { get; set; }
    [ObservableProperty] public partial string SecondDay { get; set; } = "0";
    [ObservableProperty] public partial bool IsEssential { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string Payee { get; set; } = "";

    public bool IsTransferLike => Kind is ScheduleKind.Transfer or ScheduleKind.Savings or ScheduleKind.DebtPayment;
    public bool ShowCategory => !IsTransferLike;
    public bool IsSemiMonthly => Frequency == Frequency.SemiMonthly;
    public string AccountLabel => Kind == ScheduleKind.Income ? "Paid into" : IsTransferLike ? "From account" : "Paid from";

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        var amount = MoneyMath.ParseUserAmount(AmountText);
        if (amount is null or <= 0) { Error = "Enter a positive amount."; return; }
        if (Account?.Id is null) { Error = "Choose an account."; return; }
        int? second = null;
        if (IsSemiMonthly)
        {
            if (!int.TryParse(SecondDay, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sd)) { Error = "The second day must be a number (0 = last day)."; return; }
            second = sd;
        }
        var s = new Schedule(_existing?.Id ?? Guid.CreateVersion7(), Account.ProfileId!.Value, Name, Kind, Account.Id.Value, IsTransferLike ? ToAccount?.Id : null,
            IsTransferLike ? null : Category.Id, amount.Value, IsEstimate,
            new RecurrenceRule(Frequency, DateOnly.FromDateTime(FirstDate ?? DateTime.Today), EndDate is null ? null : DateOnly.FromDateTime(EndDate.Value), 1, second),
            IsEssential, IsActive, string.IsNullOrWhiteSpace(Payee) ? null : Payee.Trim());
        var errors = PlanningService.ValidateSchedule(s);
        if (errors.Count > 0) { Error = string.Join(" ", errors); return; }
        try
        {
            await _ctx.PlanningStore.SaveScheduleAsync(s);
            Close(true);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
    }

    [RelayCommand] private void Cancel() => Close(false);
}
