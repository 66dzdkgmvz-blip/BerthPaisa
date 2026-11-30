// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text.Json;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Scenarios;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Domain.Scenarios;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Scenarios;

public sealed record ScenarioRowVm(Scenario S, decimal ExpectedEnd, string ProfileName, bool ShowProfile)
{
    public string Name => S.Name;
    public string Caption => $"{S.Assumptions.Years} years · {S.Events.Count} event(s)" + (ShowProfile ? $" · {ProfileName}" : "") + (S.IsArchived ? " · archived" : "");
    public bool IsArchived => S.IsArchived;
}

public sealed record LifeEventRowVm(LifeEvent E)
{
    public string Name => E.Name;
    public string Kind => Fmt.Words(E.Kind);
    public string When => E.End is DateOnly end ? $"{E.Start:MMM yyyy} – {end:MMM yyyy}" : E.Kind is LifeEventKind.OneTimeExpense or LifeEventKind.OneTimeIncome or LifeEventKind.Purchase ? $"{E.Start:MMM yyyy}" : $"From {E.Start:MMM yyyy}";
    public string Effect => E.Kind switch
    {
        LifeEventKind.IncomeChange or LifeEventKind.Graduation => $"{MoneyMath.Format(E.Amount, showPlus: true)}/mo income",
        LifeEventKind.SpendingChange or LifeEventKind.Move or LifeEventKind.Custom => $"{MoneyMath.Format(E.Amount, showPlus: true)}/mo spending",
        LifeEventKind.OneTimeExpense => $"{MoneyMath.Format(-E.Amount, showPlus: true)} once",
        LifeEventKind.OneTimeIncome => $"{MoneyMath.Format(E.Amount, showPlus: true)} once",
        LifeEventKind.Purchase => $"{MoneyMath.Format(E.Amount, whole: true)} purchase, {MoneyMath.Format(E.DownPayment, whole: true)} down" + (E.Amount > E.DownPayment ? $", financed at {MoneyMath.FormatPercent(E.Apr, 2)} over {E.TermMonths} mo" : ""),
        _ => "",
    };
}

public sealed record VariantRowVm(ProjectionSummary S, string Variant)
{
    public decimal EndNetWorth => S.EndNetWorth;
    public decimal EndCash => S.EndCash;
    public decimal EndInvestments => S.EndInvestments;
    public decimal EndDebt => S.EndDebt;
    public string LowestCash => $"{MoneyMath.Format(S.LowestCash, whole: true)} ({S.LowestCashMonth:MMM yyyy})";
    public string Shortfall => S.FirstShortfall is DateOnly d ? $"Runs short {d:MMM yyyy}" : "No shortfall";
    public bool HasShortfall => S.FirstShortfall is not null;
    public string DebtFree => S.DebtFree is DateOnly d ? $"Debt-free {d:MMM yyyy}" : "Not debt-free in this horizon";
    public decimal TotalInterest => S.TotalInterest;
    public decimal FirstYearSurplus => S.AverageMonthlySurplusFirstYear;
}

public sealed record ScenarioRunRowVm(ScenarioRun Run, decimal? ExpectedEnd)
{
    public string Label => string.IsNullOrWhiteSpace(Run.Label) ? "Saved run" : Run.Label!;
    public string Caption => $"{Run.CreatedUtc.LocalDateTime:MMM d, yyyy h:mm tt} · {Run.CalcVersion}" + (ExpectedEnd is decimal e ? $" · expected {MoneyMath.Format(e, whole: true)}" : "");
}

public sealed partial class GoalAdjustmentRowVm : ObservableObject
{
    public GoalAdjustmentRowVm(Goal goal, GoalAdjustment? adj)
    {
        Goal = goal;
        PlannedText = (adj?.PlannedMonthly ?? goal.PlannedMonthly).ToString("0.00", CultureInfo.InvariantCulture);
        TargetDate = (adj?.TargetDate ?? goal.TargetDate)?.ToDateTime(TimeOnly.MinValue);
    }

    public Goal Goal { get; }
    public string Name => Goal.Name;
    public string Current => $"Now {MoneyMath.Format(Goal.PlannedMonthly)}/mo" + (Goal.TargetDate is DateOnly d ? $", by {d:MMM yyyy}" : "");
    [ObservableProperty] public partial string PlannedText { get; set; }
    [ObservableProperty] public partial DateTime? TargetDate { get; set; }

    /// <summary>The proposed change, or null when nothing differs from the real goal. Throws on an unreadable amount.</summary>
    public GoalAdjustment? ToAdjustment()
    {
        var planned = MoneyMath.ParseUserAmount(PlannedText);
        if (planned is null or < 0) throw new ValidationException([$"“{Name}”: enter the planned monthly amount as a number of zero or more."]);
        var date = TargetDate is DateTime t ? DateOnly.FromDateTime(t) : (DateOnly?)null;
        var pm = planned.Value != Goal.PlannedMonthly ? planned : null;
        var td = date is not null && date != Goal.TargetDate ? date : null;
        return pm is null && td is null ? null : new GoalAdjustment(Goal.Id, pm, td);
    }
}

public sealed partial class ScenariosViewModel : WorkspacePageViewModel
{
    private List<LifeEvent> _events = [];

    public ScenariosViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Scenarios";

    [ObservableProperty] public partial IReadOnlyList<ScenarioRowVm> Scenarios { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] public partial ScenarioRowVm? Selected { get; set; }
    [ObservableProperty] public partial bool ShowArchived { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    public bool HasSelection => Selected is not null;

    // Editor
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Years { get; set; } = "10";
    [ObservableProperty] public partial string IncomeGrowth { get; set; } = "3";
    [ObservableProperty] public partial string Inflation { get; set; } = "3";
    [ObservableProperty] public partial string InvestmentReturn { get; set; } = "6";
    [ObservableProperty] public partial string CashReturn { get; set; } = "2";
    [ObservableProperty] public partial string ShareInvested { get; set; } = "50";
    [ObservableProperty] public partial string MinimumCash { get; set; } = "0";
    [ObservableProperty] public partial string StartCash { get; set; } = "0";
    [ObservableProperty] public partial string StartInvestments { get; set; } = "0";
    [ObservableProperty] public partial string StartOther { get; set; } = "0";
    [ObservableProperty] public partial string StartIncome { get; set; } = "0";
    [ObservableProperty] public partial string StartSpending { get; set; } = "0";
    [ObservableProperty] public partial string StartCaption { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> StartDebts { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LifeEventRowVm> Events { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GoalAdjustmentRowVm> GoalRows { get; set; } = [];
    [ObservableProperty] public partial string? EditorError { get; set; }

    // Results
    [ObservableProperty] public partial IReadOnlyList<VariantRowVm> Variants { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LineSeries> NetWorthChart { get; set; } = [];
    [ObservableProperty] public partial string AssumptionsLabel { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ScenarioRunRowVm> Runs { get; set; } = [];
    [ObservableProperty] public partial string RunLabel { get; set; } = "";
    [ObservableProperty] public partial string? RunStatus { get; set; }

    partial void OnShowArchivedChanged(bool value) => _ = RefreshAsync();
    partial void OnSelectedChanged(ScenarioRowVm? value) => _ = LoadEditorAsync(value?.S);

    protected override async Task LoadAsync()
    {
        var list = await Ctx.Scenarios.Store.ScenariosAsync(Ctx.Scope, ShowArchived);
        Scenarios = list.Select(s => new ScenarioRowVm(s, ScenarioService.Run(s).Single(r => r.Variant == "Expected").Summary.EndNetWorth, Ctx.ProfileName(s.ProfileId), Ctx.IsOverview)).ToList();
        IsEmpty = Scenarios.Count == 0;
        var keep = Scenarios.FirstOrDefault(r => r.S.Id == Selected?.S.Id) ?? Scenarios.FirstOrDefault();
        if (ReferenceEquals(keep, Selected)) return;
        Selected = keep;
    }

    private static string Pct(decimal ratio) => (ratio * 100m).ToString("0.##", CultureInfo.InvariantCulture);
    private static string Amt(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private async Task LoadEditorAsync(Scenario? s)
    {
        EditorError = RunStatus = null;
        if (s is null) { Variants = []; NetWorthChart = []; Runs = []; GoalRows = []; Events = []; return; }
        Name = s.Name;
        var a = s.Assumptions;
        Years = a.Years.ToString(CultureInfo.InvariantCulture);
        IncomeGrowth = Pct(a.IncomeGrowth);
        Inflation = Pct(a.Inflation);
        InvestmentReturn = Pct(a.InvestmentReturn);
        CashReturn = Pct(a.CashReturn);
        ShareInvested = Pct(a.ShareOfSurplusInvested);
        MinimumCash = Amt(a.MinimumCashBuffer);
        StartCash = Amt(s.Start.Cash);
        StartInvestments = Amt(s.Start.Investments);
        StartOther = Amt(s.Start.OtherAssets);
        StartIncome = Amt(s.Start.MonthlyIncome);
        StartSpending = Amt(s.Start.MonthlySpending);
        StartCaption = $"Captured from your records on {s.Start.AsOf:MMM d, yyyy}. Later changes to your records don't change this scenario unless you recapture.";
        StartDebts = s.Start.Debts.Select(d => $"{d.Name}: {MoneyMath.Format(d.Balance)} at {MoneyMath.FormatPercent(d.Apr, 2)}, {MoneyMath.Format(d.MonthlyPayment)}/mo").ToList();
        _events = s.Events.ToList();
        Events = _events.Select(e => new LifeEventRowVm(e)).ToList();
        var goals = (await Ctx.PlanningStore.GoalsAsync(ProfileScope.Single(s.ProfileId))).Where(g => g.Status == GoalStatus.Active).ToList();
        GoalRows = goals.Select(g => new GoalAdjustmentRowVm(g, s.GoalAdjustments.FirstOrDefault(x => x.GoalId == g.Id))).ToList();
        ShowResults(s);
        await LoadRunsAsync(s.Id);
    }

    private void ShowResults(Scenario s)
    {
        var results = ScenarioService.Run(s);
        Variants = results.Select(r => new VariantRowVm(r.Summary, r.Variant)).ToList();
        var start = new ChartPoint(s.Start.AsOf, s.Start.Cash + s.Start.Investments + s.Start.OtherAssets - s.Start.Debts.Sum(d => d.Balance));
        string Brush(string v) => v switch { "Conservative" => "Bp.Liability", "Optimistic" => "Bp.Positive", _ => "Bp.Accent" };
        NetWorthChart = results.Select(r => new LineSeries($"{r.Variant} net worth", r.Months.Select(m => new ChartPoint(m.Month, m.NetWorth)).Prepend(start).ToList(), Brush(r.Variant), Dashed: true)).ToList();
        var a = s.Assumptions;
        AssumptionsLabel = $"Expected: {MoneyMath.FormatPercent(a.InvestmentReturn, 1)} investment return, {MoneyMath.FormatPercent(a.IncomeGrowth, 1)} income growth, {MoneyMath.FormatPercent(a.Inflation, 1)} inflation. " +
                           "Conservative uses 2 points less return, 1 point less income growth and 1 point more inflation; optimistic the reverse (inflation 0.5 points lower). " +
                           "Projections are not predictions.";
    }

    private async Task LoadRunsAsync(Guid scenarioId)
    {
        var runs = await Ctx.Scenarios.Store.RunsAsync(scenarioId);
        Runs = runs.Select(r =>
        {
            decimal? expected = null;
            try { expected = JsonSerializer.Deserialize<Dictionary<string, ProjectionSummary>>(r.SummaryJson, ScenarioService.Json)?.GetValueOrDefault("Expected")?.EndNetWorth; }
            catch (JsonException) { }
            return new ScenarioRunRowVm(r, expected);
        }).ToList();
    }

    /// <summary>Reads the editor into a scenario. Returns null and sets <see cref="EditorError"/> when an input can't be read.</summary>
    private Scenario? BuildFromEditor()
    {
        EditorError = null;
        if (Selected?.S is not { } s) return null;
        static decimal? P(string t) => decimal.TryParse(t.Replace("%", "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v / 100m : null;
        if (!int.TryParse(Years, NumberStyles.Integer, CultureInfo.InvariantCulture, out var years)) { EditorError = "Enter the horizon in whole years."; return null; }
        var pcts = new[] { P(IncomeGrowth), P(Inflation), P(InvestmentReturn), P(CashReturn), P(ShareInvested) };
        if (pcts.Any(p => p is null)) { EditorError = "Enter each rate as a percentage, for example 3 or 6.5."; return null; }
        var amounts = new[] { MoneyMath.ParseUserAmount(MinimumCash), MoneyMath.ParseUserAmount(StartCash), MoneyMath.ParseUserAmount(StartInvestments),
            MoneyMath.ParseUserAmount(StartOther), MoneyMath.ParseUserAmount(StartIncome), MoneyMath.ParseUserAmount(StartSpending) };
        if (amounts.Any(x => x is null)) { EditorError = "Enter the starting amounts as numbers, for example 2500.00."; return null; }
        List<GoalAdjustment> adjustments;
        try { adjustments = GoalRows.Select(r => r.ToAdjustment()).OfType<GoalAdjustment>().ToList(); }
        catch (ValidationException ex) { EditorError = string.Join(" ", ex.Errors); return null; }
        return s with
        {
            Name = Name,
            Assumptions = new ScenarioAssumptions(years, pcts[0]!.Value, pcts[1]!.Value, pcts[2]!.Value, pcts[3]!.Value, pcts[4]!.Value, amounts[0]!.Value),
            Start = s.Start with { Cash = amounts[1]!.Value, Investments = amounts[2]!.Value, OtherAssets = amounts[3]!.Value, MonthlyIncome = amounts[4]!.Value, MonthlySpending = amounts[5]!.Value },
            Events = _events.ToList(),
            GoalAdjustments = adjustments,
        };
    }

    private async Task<Scenario?> SaveEditorAsync()
    {
        var s = BuildFromEditor();
        if (s is null) return null;
        try { await Ctx.Scenarios.SaveAsync(s); }
        catch (ValidationException ex) { EditorError = string.Join(" ", ex.Errors); return null; }
        return s;
    }

    [RelayCommand]
    private async Task SaveAndRunAsync()
    {
        var s = await SaveEditorAsync();
        if (s is null) return;
        ShowResults(s);
        await RefreshAsync();
        Ctx.Main.ShowToast("Scenario saved. Your real records were not changed.");
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        var s = await Ctx.Scenarios.CreateAsync(Ctx.WriteProfile.Id, $"Plan {Scenarios.Count + 1}", Ctx.CashFlowOptions);
        await RefreshAsync();
        Selected = Scenarios.FirstOrDefault(r => r.S.Id == s.Id);
    }

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        if (Selected?.S is not { } src) return;
        var s = await Ctx.Scenarios.CreateAsync(src.ProfileId, (src.Name + " (copy)")[..Math.Min(80, src.Name.Length + 7)], Ctx.CashFlowOptions, src);
        await RefreshAsync();
        Selected = Scenarios.FirstOrDefault(r => r.S.Id == s.Id);
    }

    [RelayCommand]
    private async Task RecaptureAsync()
    {
        if (Selected?.S is not { } s) return;
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog("Recapture the starting point?",
                "Cash, investments, debts, income and spending are read again from your current records, replacing the values in this scenario. Assumptions and events are kept.", "Recapture")))
            return;
        var start = await Ctx.Scenarios.CaptureStartAsync(s.ProfileId, Ctx.CashFlowOptions);
        await Ctx.Scenarios.SaveAsync(s with { Start = start });
        await RefreshAsync();
        await LoadEditorAsync(Scenarios.First(r => r.S.Id == s.Id).S);
    }

    [RelayCommand]
    private async Task ToggleArchiveAsync()
    {
        if (Selected?.S is not { } s) return;
        await Ctx.Scenarios.SaveAsync(s with { IsArchived = !s.IsArchived });
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Selected?.S is not { } s) return;
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Delete {s.Name}?", "The scenario and its saved runs are removed. Your real records are not affected.", "Delete", destructive: true))) return;
        await Ctx.Scenarios.Store.DeleteAsync(s.Id);
        Selected = null;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task AddEventAsync()
    {
        var dlg = new LifeEventDialog(null);
        if (!await Ctx.Main.ShowDialogAsync(dlg) || dlg.Result is null) return;
        _events.Add(dlg.Result);
        await AfterEventsChangedAsync();
    }

    [RelayCommand]
    private async Task EditEventAsync(LifeEventRowVm row)
    {
        var dlg = new LifeEventDialog(row.E);
        if (!await Ctx.Main.ShowDialogAsync(dlg) || dlg.Result is null) return;
        var i = _events.FindIndex(e => e.Id == row.E.Id);
        if (i >= 0) _events[i] = dlg.Result;
        await AfterEventsChangedAsync();
    }

    [RelayCommand]
    private async Task RemoveEventAsync(LifeEventRowVm row)
    {
        _events.RemoveAll(e => e.Id == row.E.Id);
        await AfterEventsChangedAsync();
    }

    private async Task AfterEventsChangedAsync()
    {
        Events = _events.Select(e => new LifeEventRowVm(e)).ToList();
        var s = await SaveEditorAsync();
        if (s is not null) ShowResults(s);
    }

    [RelayCommand]
    private async Task SaveRunAsync()
    {
        var s = await SaveEditorAsync();
        if (s is null) return;
        await Ctx.Scenarios.SaveRunAsync(s, string.IsNullOrWhiteSpace(RunLabel) ? null : RunLabel.Trim()[..Math.Min(60, RunLabel.Trim().Length)]);
        RunLabel = "";
        await LoadRunsAsync(s.Id);
        RunStatus = "Run saved with its exact inputs, so it can be inspected and reproduced later.";
    }

    [RelayCommand]
    private void VerifyRun(ScenarioRunRowVm row)
    {
        var again = ScenarioService.Reproduce(row.Run);
        var json = JsonSerializer.Serialize(again.ToDictionary(r => r.Variant, r => r.Summary), ScenarioService.Json);
        RunStatus = json == row.Run.SummaryJson
            ? $"“{row.Label}” reproduced exactly from its stored inputs."
            : row.Run.CalcVersion != ProjectionEngine.CalcVersion
                ? $"“{row.Label}” was calculated with {row.Run.CalcVersion}; the current engine ({ProjectionEngine.CalcVersion}) gives a different result."
                : $"“{row.Label}” did not reproduce exactly. Details were written to the diagnostic log.";
        if (json != row.Run.SummaryJson) Ctx.Host.Log.Info("scenario.reproduce.mismatch", ("version", row.Run.CalcVersion));
    }

    [RelayCommand]
    private async Task ApplyToGoalsAsync()
    {
        var s = await SaveEditorAsync();
        if (s is null) return;
        var preview = await Ctx.Scenarios.PreviewApplyAsync(s);
        if (preview.Count == 0) { Ctx.Main.ShowToast("No goal changes to apply. Change a goal's planned amount or date below first."); return; }
        var dlg = new ApplyScenarioDialog(s.Name, preview);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        var n = await Ctx.Scenarios.ApplyGoalAdjustmentsAsync(s, Ctx.CashFlowOptions, userApproved: true);
        Ctx.NotifyDataChanged();
        Ctx.Main.ShowToast($"{n} goal(s) updated. Each goal's previous result was saved in its history.");
    }
}

public sealed partial class LifeEventDialog : DialogViewModel
{
    private readonly LifeEvent? _existing;

    public LifeEventDialog(LifeEvent? e)
    {
        _existing = e;
        Kind = e?.Kind ?? LifeEventKind.SpendingChange;
        EventName = e?.Name ?? "";
        Start = (e?.Start ?? WorkspaceContext.Today.AddMonths(1)).ToDateTime(TimeOnly.MinValue);
        End = e?.End?.ToDateTime(TimeOnly.MinValue);
        Amount = e is null ? "" : e.Amount.ToString("0.00", CultureInfo.InvariantCulture);
        DownPayment = (e?.DownPayment ?? 0).ToString("0.00", CultureInfo.InvariantCulture);
        Apr = ((e?.Apr ?? 0) * 100m).ToString("0.##", CultureInfo.InvariantCulture);
        TermMonths = (e?.TermMonths ?? 60).ToString(CultureInfo.InvariantCulture);
        AssetChange = ((e?.AssetAnnualChange ?? 0) * 100m).ToString("0.##", CultureInfo.InvariantCulture);
    }

    public override string Title => _existing is null ? "Add life event" : "Edit life event";
    public override double DialogWidth => 540;
    public LifeEventKind[] Kinds { get; } = Enum.GetValues<LifeEventKind>();
    public LifeEvent? Result { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPurchase), nameof(IsRecurring), nameof(AmountLabel), nameof(Hint))]
    public partial LifeEventKind Kind { get; set; }
    [ObservableProperty] public partial string EventName { get; set; }
    [ObservableProperty] public partial DateTime? Start { get; set; }
    [ObservableProperty] public partial DateTime? End { get; set; }
    [ObservableProperty] public partial string Amount { get; set; }
    [ObservableProperty] public partial string DownPayment { get; set; }
    [ObservableProperty] public partial string Apr { get; set; }
    [ObservableProperty] public partial string TermMonths { get; set; }
    [ObservableProperty] public partial string AssetChange { get; set; }

    public bool IsPurchase => Kind == LifeEventKind.Purchase;
    public bool IsRecurring => Kind is not (LifeEventKind.OneTimeExpense or LifeEventKind.OneTimeIncome or LifeEventKind.Purchase);
    public string AmountLabel => Kind switch
    {
        LifeEventKind.IncomeChange or LifeEventKind.Graduation => "Monthly income change (+/−)",
        LifeEventKind.Purchase => "Price",
        LifeEventKind.OneTimeExpense or LifeEventKind.OneTimeIncome => "Amount",
        _ => "Monthly spending change (+/−)",
    };
    public string Hint => Kind switch
    {
        LifeEventKind.Purchase => "The down payment comes from cash; the rest is financed as a new loan. The asset's value changes by the yearly rate (negative for a car).",
        LifeEventKind.Graduation => "For example, a new salary after graduating: enter the monthly change in take-home income.",
        LifeEventKind.Move => "For example, higher rent after moving: enter the monthly change in spending.",
        _ => "",
    };

    [RelayCommand]
    private void Save()
    {
        Error = null;
        static decimal? N(string s) => decimal.TryParse(s.Replace(",", "").Replace("$", "").Replace("%", "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
        var amount = N(Amount);
        if (amount is null) { Error = "Enter the amount as a number."; return; }
        if (!IsRecurring && amount < 0) { Error = "Enter a positive amount."; return; }
        var down = IsPurchase ? N(DownPayment) : 0;
        var apr = IsPurchase ? N(Apr) : 0;
        var change = IsPurchase ? N(AssetChange) : 0;
        if (down is null || apr is null || change is null) { Error = "Enter the down payment, APR and yearly value change as numbers."; return; }
        var term = 0;
        if (IsPurchase && !int.TryParse(TermMonths, NumberStyles.Integer, CultureInfo.InvariantCulture, out term)) { Error = "Enter the loan term in months."; return; }
        var name = string.IsNullOrWhiteSpace(EventName) ? Fmt.Words(Kind) : EventName.Trim();
        var start = DateOnly.FromDateTime(Start ?? DateTime.Today);
        var e = new LifeEvent(_existing?.Id ?? Guid.CreateVersion7(), name[..Math.Min(80, name.Length)], Kind, start,
            IsRecurring && End is DateTime end ? DateOnly.FromDateTime(end) : null, MoneyMath.Round(amount.Value),
            MoneyMath.Round(down.Value), apr.Value / 100m, term, change.Value / 100m);
        var errors = ProjectionEngine.Validate(ScenarioService.DefaultAssumptions, [e]);
        if (errors.Count > 0) { Error = string.Join(" ", errors); return; }
        Result = e;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class ApplyScenarioDialog(string scenarioName, IReadOnlyList<ApplyPreviewLine> lines) : DialogViewModel
{
    public override string Title => "Apply to your goals?";
    public override double DialogWidth => 560;
    public string Explanation => $"These changes from “{scenarioName}” will be made to your real goals. Each goal's current result is saved in its history first. Nothing else changes, and no money is moved.";
    public IReadOnlyList<ApplyPreviewLine> Lines { get; } = lines;

    [RelayCommand] private void Apply() => Close(true);
    [RelayCommand] private void Cancel() => Close(false);
}
