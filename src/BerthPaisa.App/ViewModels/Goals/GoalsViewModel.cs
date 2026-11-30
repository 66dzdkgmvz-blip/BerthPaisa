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
using BerthPaisa.Domain.Formulas;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Goals;

public sealed record GoalCardVm(GoalView View, GoalPlan? Plan, string BrushKey, string ProfileName, bool ShowProfile)
{
    public Goal Goal => View.Goal;
    public string Name => Goal.Name;
    public string KindLabel => Goal.Kind switch
    {
        GoalKind.EmergencyFund => "Emergency fund", GoalKind.HomeDownPayment => "Home down payment", GoalKind.DebtPayoff => "Debt payoff", _ => Goal.Kind.ToString(),
    } + $" · priority {Goal.Priority}" + (Goal.Status != GoalStatus.Active ? $" · {Goal.Status.ToString().ToLowerInvariant()}" : "");
    public decimal Current => View.Current;
    public string TargetText => View.Evaluation.Target is decimal t ? MoneyMath.Format(t) : "—";
    public double Progress => (double)View.Evaluation.Progress;
    public bool IsComplete => View.Evaluation.IsComplete;
    public string? Error => View.Evaluation.Error;
    public string CurrentSource => View.CurrentSource;
    public string Deadline => Goal.TargetDate is DateOnly d ? $"Target {d:MMM yyyy}" : "No target date";
    public string Required => View.Evaluation.RequiredMonthly is decimal r ? $"{MoneyMath.Format(r)}/mo needed to hit the date" : "";
    public string Planned => Goal.PlannedMonthly > 0 ? $"You plan {MoneyMath.Format(Goal.PlannedMonthly)}/mo" : "No monthly cap (takes what's available)";
    public string Projection => View.Evaluation.IsComplete ? "Reached" :
        Plan?.CompletionDate is DateOnly c ? $"With current priorities: {c:MMM yyyy}" : "Not reachable with the current surplus";
    public string Allocation => Plan is null ? "" : $"This month's plan: {MoneyMath.Format(Plan.FirstMonthAllocation)}";
    public bool MissesTarget => Plan?.MissesTargetDate == true;
    public IReadOnlyList<string> Notes => Plan?.Explanations ?? [];
    public bool HasFormula => !string.IsNullOrWhiteSpace(Goal.TargetFormula);
    public string FormulaText => HasFormula ? $"Target = {Goal.TargetFormula}  (formula v{Goal.FormulaVersion})" : "";
}

public sealed partial class GoalsViewModel : WorkspacePageViewModel
{
    public GoalsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Goals & Planning";

    [ObservableProperty] public partial IReadOnlyList<GoalCardVm> Goals { get; set; } = [];
    [ObservableProperty] public partial decimal Surplus { get; set; }
    [ObservableProperty] public partial IReadOnlyList<SurplusLine> SurplusLines { get; set; } = [];
    [ObservableProperty] public partial string SurplusOverrideText { get; set; } = "";
    [ObservableProperty] public partial string AveragesNote { get; set; } = "";
    [ObservableProperty] public partial decimal Unallocated { get; set; }
    [ObservableProperty] public partial IReadOnlyList<LineSeries> Timeline { get; set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    protected override async Task LoadAsync()
    {
        var minDebt = (await Ctx.PlanningStore.SchedulesAsync(Ctx.Scope)).Where(s => s.Kind == Domain.Planning.ScheduleKind.DebtPayment).Sum(s => s.Amount * s.Rule.PerMonth);
        var overview = await Ctx.Planning.GoalsOverviewAsync(Ctx.Scope, Ctx.CashFlowOptions, Ctx.Current.GoalSurplusOverride, MoneyMath.Round(minDebt));
        Surplus = overview.Surplus;
        SurplusLines = overview.SurplusLines;
        Unallocated = overview.Allocation.Unallocated;
        SurplusOverrideText = Ctx.Current.GoalSurplusOverride?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        AveragesNote = overview.Averages.MonthsUsed == 0
            ? "No completed months of history yet, so income and spending averages are zero. Set the monthly amount manually below."
            : $"Averages use {overview.Averages.MonthsUsed} full month(s) of your records.";
        var plans = overview.Allocation.Plans.ToDictionary(p => p.GoalId);
        var brushes = new[] { "Bp.Chart.1", "Bp.Chart.2", "Bp.Chart.3", "Bp.Chart.4", "Bp.Chart.5", "Bp.Chart.6", "Bp.Chart.7", "Bp.Chart.8" };
        Goals = overview.Goals.OrderBy(g => g.Goal.Priority).ThenBy(g => g.Goal.Name)
            .Select((g, i) => new GoalCardVm(g, plans.GetValueOrDefault(g.Goal.Id), brushes[i % brushes.Length], Ctx.ProfileName(g.Goal.ProfileId), Ctx.IsOverview)).ToList();
        IsEmpty = Goals.Count == 0;
        Timeline = Goals.Where(g => plans.ContainsKey(g.Goal.Id)).Select(g => new LineSeries(g.Name,
                overview.Allocation.Timeline.Take(60).Select(t => new ChartPoint(t.Month, t.Balances.GetValueOrDefault(g.Goal.Id))).Prepend(new ChartPoint(WorkspaceContext.Today, g.Current)).ToList(),
                g.BrushKey, Dashed: true)).ToList();
    }

    [RelayCommand]
    private async Task SaveOverrideAsync()
    {
        decimal? value = null;
        if (!string.IsNullOrWhiteSpace(SurplusOverrideText))
        {
            value = MoneyMath.ParseUserAmount(SurplusOverrideText);
            if (value is null or < 0) { Ctx.Main.ShowToast("Enter a monthly amount of zero or more, or leave it blank to use your averages."); return; }
        }
        await Ctx.UpdateSettingsAsync(s => s with { GoalSurplusOverride = value });
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        if (Ctx.IsOverview) { Ctx.Main.ShowToast("Goals belong to a profile. Choose a profile in the top bar first."); return; }
        var dlg = await GoalEditorDialog.CreateAsync(Ctx, null);
        if (await Ctx.Main.ShowDialogAsync(dlg)) { await RefreshAsync(); Ctx.NotifyDataChanged(); }
    }

    [RelayCommand]
    private async Task EditAsync(GoalCardVm g)
    {
        var dlg = await GoalEditorDialog.CreateAsync(Ctx, g.Goal);
        if (await Ctx.Main.ShowDialogAsync(dlg)) { await RefreshAsync(); Ctx.NotifyDataChanged(); }
    }

    [RelayCommand]
    private async Task ContributeAsync(GoalCardVm g)
    {
        if (g.Goal.LinkedAccountId is not null)
        {
            Ctx.Main.ShowToast("This goal tracks a linked account's balance. Record a transfer into that account instead.");
            return;
        }
        var dlg = new ContributionDialog(g.Name);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        await Ctx.PlanningStore.AddContributionAsync(new GoalContribution(Guid.CreateVersion7(), g.Goal.Id, dlg.SelectedDate, dlg.ParsedAmount, dlg.Note));
        Ctx.Main.ShowToast("Contribution recorded. This is a record for the goal only; no money was moved.");
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task MoveUpAsync(GoalCardVm g) => await SwapPriorityAsync(g, -1);

    [RelayCommand]
    private async Task MoveDownAsync(GoalCardVm g) => await SwapPriorityAsync(g, +1);

    private async Task SwapPriorityAsync(GoalCardVm g, int dir)
    {
        var list = Goals.Where(x => x.Goal.ProfileId == g.Goal.ProfileId).ToList();
        var i = list.IndexOf(g);
        var j = i + dir;
        if (j < 0 || j >= list.Count) return;
        // Renumber the profile's goals 1..n in the new order so priorities are always distinct.
        (list[i], list[j]) = (list[j], list[i]);
        for (var k = 0; k < list.Count; k++)
            if (list[k].Goal.Priority != k + 1)
                await Ctx.PlanningStore.SaveGoalAsync(list[k].Goal with { Priority = k + 1 });
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task SnapshotAsync(GoalCardVm g)
    {
        await Ctx.Planning.SnapshotGoalAsync(g.Goal, Ctx.CashFlowOptions, $"Saved {DateTime.Now:MMM d, yyyy}");
        Ctx.Main.ShowToast("Snapshot saved. It keeps today's inputs, formula version and result.");
    }

    [RelayCommand]
    private async Task HistoryAsync(GoalCardVm g)
    {
        var versions = await Ctx.PlanningStore.FormulaHistoryAsync(g.Goal.Id);
        var snaps = await Ctx.PlanningStore.SnapshotsAsync("goal", g.Goal.Id.ToString());
        await Ctx.Main.ShowDialogAsync(new GoalHistoryDialog(g.Name, versions, snaps));
    }
}

public sealed partial class GoalInputVm : ObservableObject
{
    private readonly GoalEditorDialog _owner;

    public GoalInputVm(GoalEditorDialog owner, string label, string value, string? key = null)
    {
        _owner = owner;
        Label = label;
        Value = value;
        _key = key;
    }

    private readonly string? _key;
    [ObservableProperty] public partial string Label { get; set; }
    [ObservableProperty] public partial string Value { get; set; }
    public string Key => _key ?? FormulaEngine.ToIdentifier(Label);

    partial void OnLabelChanged(string value) { OnPropertyChanged(nameof(Key)); _owner.Revalidate(); }
    partial void OnValueChanged(string value) => _owner.Revalidate();

    [RelayCommand] private void Remove() => _owner.RemoveInput(this);
}

public sealed partial class DependencyOptionVm(Goal goal, bool selected) : ObservableObject
{
    public Goal Goal { get; } = goal;
    public string Name => Goal.Name;
    [ObservableProperty] public partial bool IsSelected { get; set; } = selected;
}

public sealed record GoalTemplate(string Name, GoalKind Kind, string? Formula, decimal? Fixed, (string Label, decimal Value)[] Inputs, decimal AnnualReturn, string Description);

public sealed partial class GoalEditorDialog : DialogViewModel
{
    private readonly WorkspaceContext _ctx;
    private readonly Goal? _existing;
    private IReadOnlyDictionary<string, decimal> _builtIns = new Dictionary<string, decimal>();

    public static readonly GoalTemplate[] Templates =
    [
        new("Emergency fund", GoalKind.EmergencyFund, "months * monthly_essential_spending", null, [("Months", 6)], 0, "Months of essential spending, from your own averages."),
        new("Vehicle", GoalKind.Vehicle, "price * down_payment_percent / 100 + fees", null, [("Price", 30000), ("Down payment percent", 20), ("Fees", 1500)], 0, "A down payment plus taxes and fees."),
        new("Home down payment", GoalKind.HomeDownPayment, "home_price * (down_payment_percent + closing_cost_percent) / 100", null,
            [("Home price", 400000), ("Down payment percent", 20), ("Closing cost percent", 3)], 0, "Down payment plus estimated closing costs."),
        new("Education", GoalKind.Education, "cost_per_year * years", null, [("Cost per year", 15000), ("Years", 4)], 0, "Tuition and costs over several years."),
        new("Travel", GoalKind.Travel, null, 3000m, [], 0, "A fixed amount for a trip."),
        new("Debt payoff", GoalKind.DebtPayoff, "starting_debt", null, [("Starting debt", 0)], 0, "Link a card or loan; progress is how much of the starting debt is paid."),
        new("Investment target", GoalKind.Investment, null, 100000m, [], 0.05m, "A target portfolio value with an assumed return (an estimate, not a promise)."),
        new("Custom goal", GoalKind.Custom, null, 1000m, [], 0, "Start from a blank goal."),
    ];

    private GoalEditorDialog(WorkspaceContext ctx, Goal? existing, IReadOnlyList<AccountOption> accounts, IReadOnlyList<Goal> others)
    {
        _ctx = ctx;
        _existing = existing;
        Accounts = [new AccountOption(null, "No linked account", "", null, null), .. accounts];
        Kinds = Enum.GetValues<GoalKind>();
        Dependencies = others.Where(o => o.Id != existing?.Id).Select(o => new DependencyOptionVm(o, existing?.DependsOn.Contains(o.Id) == true)).ToList();
        if (existing is null)
        {
            Priority = (others.Count + 1).ToString(CultureInfo.InvariantCulture);
            ApplyTemplate(Templates[0]);
            LinkedAccount = Accounts[0];
            return;
        }
        Name = existing.Name;
        Kind = existing.Kind;
        UseFormula = !string.IsNullOrWhiteSpace(existing.TargetFormula);
        Formula = existing.TargetFormula ?? "";
        FixedTarget = existing.FixedTarget?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        foreach (var i in existing.Inputs) Inputs.Add(new GoalInputVm(this, i.Label, i.Value.ToString(CultureInfo.InvariantCulture), i.Key));
        TargetDate = existing.TargetDate?.ToDateTime(TimeOnly.MinValue);
        Priority = existing.Priority.ToString(CultureInfo.InvariantCulture);
        Planned = existing.PlannedMonthly.ToString("0.00", CultureInfo.InvariantCulture);
        Starting = existing.ManualCurrent.ToString("0.00", CultureInfo.InvariantCulture);
        ReturnPercent = (existing.AnnualReturn * 100m).ToString("0.##", CultureInfo.InvariantCulture);
        LinkedAccount = Accounts.FirstOrDefault(a => a.Id == existing.LinkedAccountId) ?? Accounts[0];
        Notes = existing.Notes ?? "";
        Status = existing.Status;
    }

    public static async Task<GoalEditorDialog> CreateAsync(WorkspaceContext ctx, Goal? existing)
    {
        var pid = existing?.ProfileId ?? ctx.WriteProfile.Id;
        var accounts = (await ctx.Store.AccountsAsync(ProfileScope.Single(pid))).Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList();
        var others = await ctx.PlanningStore.GoalsAsync(ProfileScope.Single(pid));
        var dlg = new GoalEditorDialog(ctx, existing, accounts, others) { _builtIns = await ctx.Planning.BuiltInsAsync(ProfileScope.Single(pid), ctx.CashFlowOptions) };
        dlg.Revalidate();
        return dlg;
    }

    public override string Title => _existing is null ? "New goal" : "Edit goal";
    public override double DialogWidth => 680;
    public bool IsNew => _existing is null;
    public IReadOnlyList<GoalTemplate> TemplateList => Templates;
    public IReadOnlyList<AccountOption> Accounts { get; }
    public GoalKind[] Kinds { get; }
    public GoalStatus[] Statuses { get; } = Enum.GetValues<GoalStatus>();
    public ObservableCollection<GoalInputVm> Inputs { get; } = [];
    public IReadOnlyList<DependencyOptionVm> Dependencies { get; }
    public bool HasDependencies => Dependencies.Count > 0;
    public string BuiltInHelp => string.Join("\n", GoalVariables.BuiltIns.Select(b => $"{b.Key} — {b.Description}" + (_builtIns.TryGetValue(b.Key, out var v) ? $" (now {MoneyMath.Format(v)})" : "")));
    public string FunctionHelp => string.Join("\n", FormulaEngine.Functions.Values.Select(f => f.Help));

    [ObservableProperty] public partial GoalTemplate? Template { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial GoalKind Kind { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UseFixed))] public partial bool UseFormula { get; set; }
    [ObservableProperty] public partial string Formula { get; set; } = "";
    [ObservableProperty] public partial string FixedTarget { get; set; } = "";
    [ObservableProperty] public partial DateTime? TargetDate { get; set; }
    [ObservableProperty] public partial string Priority { get; set; } = "1";
    [ObservableProperty] public partial string Planned { get; set; } = "0.00";
    [ObservableProperty] public partial string Starting { get; set; } = "0.00";
    [ObservableProperty] public partial string ReturnPercent { get; set; } = "0";
    [ObservableProperty] public partial AccountOption? LinkedAccount { get; set; }
    [ObservableProperty] public partial string Notes { get; set; } = "";
    [ObservableProperty] public partial GoalStatus Status { get; set; } = GoalStatus.Active;
    [ObservableProperty] public partial string? FormulaStatus { get; set; }
    [ObservableProperty] public partial bool FormulaOk { get; set; }
    [ObservableProperty] public partial string? Preview { get; set; }

    public bool UseFixed => !UseFormula;

    partial void OnTemplateChanged(GoalTemplate? value) { if (value is not null) ApplyTemplate(value); }
    partial void OnFormulaChanged(string value) => Revalidate();
    partial void OnUseFormulaChanged(bool value) => Revalidate();
    partial void OnFixedTargetChanged(string value) => Revalidate();

    private void ApplyTemplate(GoalTemplate t)
    {
        Name = t.Name == "Custom goal" ? "" : t.Name;
        Kind = t.Kind;
        UseFormula = t.Formula is not null;
        Formula = t.Formula ?? "";
        FixedTarget = t.Fixed?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        ReturnPercent = (t.AnnualReturn * 100m).ToString("0.##", CultureInfo.InvariantCulture);
        Inputs.Clear();
        foreach (var (label, value) in t.Inputs) Inputs.Add(new GoalInputVm(this, label, value.ToString(CultureInfo.InvariantCulture)));
        Revalidate();
    }

    [RelayCommand] private void AddInput() { Inputs.Add(new GoalInputVm(this, $"Input {Inputs.Count + 1}", "0")); Revalidate(); }

    [RelayCommand] private void SetTargetMode(string mode) => UseFormula = mode == "formula";

    public void RemoveInput(GoalInputVm i) { Inputs.Remove(i); Revalidate(); }

    /// <summary>Live validation: syntax, unknown names, and a preview evaluated with the current inputs and built-ins.</summary>
    public void Revalidate()
    {
        if (!UseFormula)
        {
            FormulaStatus = null;
            FormulaOk = true;
            Preview = MoneyMath.ParseUserAmount(FixedTarget) is decimal f ? $"Target: {MoneyMath.Format(f)}" : null;
            return;
        }
        var inputs = Inputs.Select(i => new GoalInput(i.Key, i.Label, decimal.TryParse(i.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0)).ToList();
        var problems = FormulaEngine.Validate(Formula, GoalVariables.Names(inputs));
        if (problems.Count > 0)
        {
            FormulaOk = false;
            FormulaStatus = string.Join(" ", problems);
            Preview = null;
            return;
        }
        var vars = new Dictionary<string, decimal>(_builtIns, StringComparer.OrdinalIgnoreCase);
        foreach (var i in inputs) vars[i.Key] = i.Value;
        vars["current"] = MoneyMath.ParseUserAmount(Starting) ?? 0;
        vars["months_left"] = TargetDate is DateTime d ? Math.Max(0, GoalMath.MonthsBetween(WorkspaceContext.Today, DateOnly.FromDateTime(d))) : 0;
        var r = FormulaEngine.Evaluate(Formula, vars);
        FormulaOk = r.Ok;
        FormulaStatus = r.Ok ? "Formula is valid." : r.Error;
        Preview = r.Value is decimal val ? $"Target with today's values: {MoneyMath.Format(MoneyMath.Round(val))}" : null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        if (!int.TryParse(Priority, NumberStyles.Integer, CultureInfo.InvariantCulture, out var prio) || prio is < 1 or > 99) { Error = "Priority must be a whole number from 1 (highest) to 99."; return; }
        var planned = MoneyMath.ParseUserAmount(Planned) ?? -1;
        var starting = MoneyMath.ParseUserAmount(Starting) ?? 0;
        if (!decimal.TryParse(ReturnPercent, NumberStyles.Number, CultureInfo.InvariantCulture, out var ret)) { Error = "Enter the expected annual return as a percentage, e.g. 4."; return; }
        decimal? fixedTarget = null;
        if (!UseFormula)
        {
            fixedTarget = MoneyMath.ParseUserAmount(FixedTarget);
            if (fixedTarget is null) { Error = "Enter a target amount."; return; }
        }
        var inputs = new List<GoalInput>();
        foreach (var i in Inputs)
        {
            if (!decimal.TryParse(i.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) { Error = $"“{i.Label}” needs a number."; return; }
            inputs.Add(new GoalInput(i.Key, i.Label.Trim(), v));
        }
        var goal = new Goal(_existing?.Id ?? Guid.CreateVersion7(), _existing?.ProfileId ?? _ctx.WriteProfile.Id, Name.Trim(), Kind, fixedTarget,
            UseFormula ? Formula.Trim() : null, _existing?.FormulaVersion ?? 0, TargetDate is null ? null : DateOnly.FromDateTime(TargetDate.Value), prio, planned,
            LinkedAccount?.Id, starting, ret / 100m, inputs, Dependencies.Where(d => d.IsSelected).Select(d => d.Goal.Id).ToList(), Status, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
        IsBusy = true;
        try
        {
            await _ctx.Planning.SaveGoalAsync(goal, _ctx.CashFlowOptions);
            Close(true);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class ContributionDialog(string goalName) : DialogViewModel
{
    public override string Title => $"Contribution to {goalName}";
    [ObservableProperty] public partial string AmountText { get; set; } = "";
    [ObservableProperty] public partial DateTime? Date { get; set; } = DateTime.Today;
    [ObservableProperty] public partial string Note { get; set; } = "";
    public DateOnly SelectedDate => DateOnly.FromDateTime(Date ?? DateTime.Today);
    public decimal ParsedAmount { get; private set; }

    [RelayCommand]
    private void Save()
    {
        var v = MoneyMath.ParseUserAmount(AmountText);
        if (v is null or 0) { Error = "Enter an amount (negative to record a withdrawal)."; return; }
        ParsedAmount = v.Value;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class GoalHistoryDialog(string name, IReadOnlyList<FormulaVersion> versions, IReadOnlyList<CalculationSnapshot> snapshots) : DialogViewModel
{
    public override string Title => $"{name}: history";
    public override double DialogWidth => 640;
    public IReadOnlyList<string> Versions { get; } = versions.Select(v => $"v{v.Version} · {v.CreatedUtc.LocalDateTime:MMM d, yyyy h:mm tt} · {v.Expression}").ToList();
    public IReadOnlyList<string> Snapshots { get; } = snapshots.Select(s => $"{s.CreatedUtc.LocalDateTime:MMM d, yyyy h:mm tt} · {s.Label} · {s.CalcVersion}\n  {s.OutputsJson}").ToList();
    public bool NoVersions => Versions.Count == 0;
    public bool NoSnapshots => Snapshots.Count == 0;
    [RelayCommand] private void Done() => Close(true);
}
