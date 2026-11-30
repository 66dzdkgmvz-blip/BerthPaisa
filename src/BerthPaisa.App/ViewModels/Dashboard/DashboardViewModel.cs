// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Domain.Planning;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Dashboard;

public enum WidgetKind { Warnings, NetWorth, MonthFlow, SafeToSpend, Forecast, Upcoming, Spending, Budget, CashFlowTrend, Goals, OwedToYou, Recent, CreditUtilization, Debt }
public enum WidgetSize { Small = 1, Medium = 2, Large = 3 }

public sealed record WidgetConfig(WidgetKind Kind, WidgetSize Size, bool Visible = true, string Chart = "default");

public interface IDashboardItem { int Span { get; } }

public abstract partial class WidgetVm : ObservableObject, IDashboardItem
{
    protected WidgetVm(WidgetConfig config) => Config = config;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Span), nameof(SizeLabel))] public partial WidgetConfig Config { get; set; }
    public int Span => (int)Config.Size;
    partial void OnConfigChanged(WidgetConfig value) => OnConfigUpdated();
    protected virtual void OnConfigUpdated() { }
    public abstract string Title { get; }
    public virtual bool SupportsChartChoice => false;
    public string SizeLabel => Config.Size switch { WidgetSize.Small => "Small", WidgetSize.Medium => "Medium", _ => "Wide" };
    [ObservableProperty] public partial bool Customizing { get; set; }
    /// <summary>Hidden automatically when there is nothing to show (e.g. no warnings), outside customize mode.</summary>
    public virtual bool HasContent => true;
}

public sealed partial class NetWorthWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Net worth";
    [ObservableProperty] public partial decimal NetWorth { get; set; }
    [ObservableProperty] public partial decimal Assets { get; set; }
    [ObservableProperty] public partial decimal Liabilities { get; set; }
    [ObservableProperty] public partial IReadOnlyList<DonutSlice> Slices { get; set; } = [];
}

public sealed partial class MonthFlowWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "This month";
    [ObservableProperty] public partial decimal Income { get; set; }
    [ObservableProperty] public partial decimal Spending { get; set; }
    [ObservableProperty] public partial decimal Net { get; set; }
    [ObservableProperty] public partial decimal OthersShare { get; set; }
    [ObservableProperty] public partial string Month { get; set; } = "";
}

public sealed partial class SafeToSpendWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Safe to spend";
    [ObservableProperty] public partial decimal Amount { get; set; }
    [ObservableProperty] public partial decimal PerDay { get; set; }
    [ObservableProperty] public partial decimal Cash { get; set; }
    [ObservableProperty] public partial string Period { get; set; } = "";
}

public sealed partial class ForecastWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Cash forecast · 60 days";
    [ObservableProperty] public partial IReadOnlyList<LineSeries> Series { get; set; } = [];
    [ObservableProperty] public partial decimal Threshold { get; set; }
    [ObservableProperty] public partial string? Warning { get; set; }
}

public sealed record UpcomingItem(string Date, string Name, decimal Amount, bool IsInflow, bool IsOverdue);

public sealed partial class UpcomingWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Upcoming bills & income";
    [ObservableProperty] public partial IReadOnlyList<UpcomingItem> Items { get; set; } = [];
}

public sealed record LegendItem(string Name, decimal Amount, string BrushKey, double Fraction);

public sealed partial class SpendingWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Spending by category";
    public override bool SupportsChartChoice => true;
    public bool IsDonut => Config.Chart == "donut";
    public bool IsBars => !IsDonut;
    protected override void OnConfigUpdated() { OnPropertyChanged(nameof(IsDonut)); OnPropertyChanged(nameof(IsBars)); }
    [ObservableProperty] public partial IReadOnlyList<DonutSlice> Slices { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LegendItem> Legend { get; set; } = [];
    [ObservableProperty] public partial decimal Total { get; set; }
}

public sealed record BudgetItem(string Name, decimal Spent, decimal Available, double Fraction, bool Over, bool Warn);

public sealed partial class BudgetWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Budget";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<BudgetItem> Items { get; set; } = [];
    [ObservableProperty] public partial bool HasBudget { get; set; }
}

public sealed partial class CashFlowTrendWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Income vs spending · 6 months";
    [ObservableProperty] public partial IReadOnlyList<BarGroup> Groups { get; set; } = [];
}

public sealed record GoalItem(string Name, decimal Current, string Target, double Progress, string Note);

public sealed partial class GoalsWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Goals";
    [ObservableProperty] public partial IReadOnlyList<GoalItem> Items { get; set; } = [];
}

public sealed partial class OwedWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Owed to you";
    [ObservableProperty] public partial decimal Total { get; set; }
    [ObservableProperty] public partial int People { get; set; }
}

public sealed record RecentRowVm(string Date, string Payee, string Category, decimal Amount, bool IsInflow, bool IsTransfer);

public sealed partial class RecentWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Recent activity";
    [ObservableProperty] public partial IReadOnlyList<RecentRowVm> Rows { get; set; } = [];
}

public sealed record UtilizationItem(string Name, decimal Owed, string Limit, double Fraction, bool High);

public sealed partial class CreditUtilizationWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Credit utilization";
    [ObservableProperty] public partial decimal Overall { get; set; }
    [ObservableProperty] public partial IReadOnlyList<UtilizationItem> Cards { get; set; } = [];
}

public sealed record DebtItem(string Name, decimal Owed, double Paid, string Note);

public sealed partial class DebtWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Debt";
    [ObservableProperty] public partial decimal Total { get; set; }
    [ObservableProperty] public partial IReadOnlyList<DebtItem> Items { get; set; } = [];
}

public sealed record WarningItem(string Text, string Severity, string? Action);

public sealed partial class WarningsWidget(WidgetConfig c) : WidgetVm(c)
{
    public override string Title => "Needs attention";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasContent))] public partial IReadOnlyList<WarningItem> Items { get; set; } = [];
    public override bool HasContent => Items.Count > 0;
}

public sealed partial class DashboardViewModel : WorkspacePageViewModel
{
    public static readonly IReadOnlyList<WidgetConfig> DefaultLayout =
    [
        new(WidgetKind.Warnings, WidgetSize.Large),
        new(WidgetKind.NetWorth, WidgetSize.Small), new(WidgetKind.MonthFlow, WidgetSize.Small), new(WidgetKind.SafeToSpend, WidgetSize.Small),
        new(WidgetKind.Forecast, WidgetSize.Medium), new(WidgetKind.Upcoming, WidgetSize.Small),
        new(WidgetKind.Spending, WidgetSize.Medium, Chart: "donut"), new(WidgetKind.Budget, WidgetSize.Small),
        new(WidgetKind.CashFlowTrend, WidgetSize.Medium), new(WidgetKind.Goals, WidgetSize.Small),
        new(WidgetKind.Recent, WidgetSize.Medium), new(WidgetKind.OwedToYou, WidgetSize.Small),
        new(WidgetKind.Debt, WidgetSize.Medium), new(WidgetKind.CreditUtilization, WidgetSize.Small),
    ];

    private static readonly JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private Guid? _layoutId;

    public DashboardViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Dashboard";
    public string Greeting => DateTime.Now.Hour switch { < 12 => "Good morning", < 18 => "Good afternoon", _ => "Good evening" };

    public ObservableCollection<WidgetVm> Widgets { get; } = [];
    [ObservableProperty] public partial bool Customizing { get; set; }
    [ObservableProperty] public partial IReadOnlyList<DashboardLayout> Layouts { get; set; } = [];
    [ObservableProperty] public partial DashboardLayout? ActiveLayout { get; set; }
    [ObservableProperty] public partial IReadOnlyList<WidgetKind> HiddenKinds { get; set; } = [];
    [ObservableProperty] public partial bool HasAccounts { get; set; } = true;
    [ObservableProperty] public partial string MonthLabel { get; set; } = "";

    private bool _switching;

    partial void OnCustomizingChanged(bool value)
    {
        foreach (var w in Widgets) w.Customizing = value;
        RebuildVisible();
    }

    partial void OnActiveLayoutChanged(DashboardLayout? value)
    {
        if (_switching || value is null) return;
        _ = SwitchLayoutAsync(value);
    }

    // Widgets currently shown (hidden ones are kept in the config list for customize mode).
    public ObservableCollection<WidgetVm> Visible { get; } = [];

    private void RebuildVisible()
    {
        Visible.Clear();
        foreach (var w in Widgets.Where(w => Customizing ? w.Config.Visible : w.Config.Visible && w.HasContent)) Visible.Add(w);
        HiddenKinds = Widgets.Where(w => !w.Config.Visible).Select(w => w.Config.Kind).ToList();
    }

    protected override async Task LoadAsync()
    {
        var t = WorkspaceContext.Today;
        MonthLabel = Fmt.MonthName(t.Year, t.Month);
        var layouts = await Ctx.PlanningStore.LayoutsAsync(Ctx.ScopeKey);
        _switching = true;
        Layouts = layouts;
        var active = layouts.FirstOrDefault(l => l.IsActive) ?? layouts.FirstOrDefault();
        ActiveLayout = active;
        _switching = false;
        _layoutId = active?.Id;
        var configs = active is null ? DefaultLayout : Parse(active.LayoutJson);
        await BuildAsync(configs);
    }

    private static IReadOnlyList<WidgetConfig> Parse(string json)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<WidgetConfig>>(json, Json) ?? [];
            // Add widgets introduced after the layout was saved (hidden), and drop duplicates.
            var kinds = list.Select(l => l.Kind).ToHashSet();
            list.AddRange(DefaultLayout.Where(d => !kinds.Contains(d.Kind)).Select(d => d with { Visible = false }));
            return list.GroupBy(l => l.Kind).Select(g => g.First()).ToList();
        }
        catch (JsonException) { return DefaultLayout; }
    }

    private async Task BuildAsync(IReadOnlyList<WidgetConfig> configs)
    {
        var widgets = configs.Select(Create).ToList();
        await FillAsync(widgets);
        Widgets.Clear();
        foreach (var w in widgets) { w.Customizing = Customizing; Widgets.Add(w); }
        RebuildVisible();
    }

    private static WidgetVm Create(WidgetConfig c) => c.Kind switch
    {
        WidgetKind.NetWorth => new NetWorthWidget(c),
        WidgetKind.MonthFlow => new MonthFlowWidget(c),
        WidgetKind.SafeToSpend => new SafeToSpendWidget(c),
        WidgetKind.Forecast => new ForecastWidget(c),
        WidgetKind.Upcoming => new UpcomingWidget(c),
        WidgetKind.Spending => new SpendingWidget(c),
        WidgetKind.Budget => new BudgetWidget(c),
        WidgetKind.CashFlowTrend => new CashFlowTrendWidget(c),
        WidgetKind.Goals => new GoalsWidget(c),
        WidgetKind.OwedToYou => new OwedWidget(c),
        WidgetKind.Recent => new RecentWidget(c),
        WidgetKind.CreditUtilization => new CreditUtilizationWidget(c),
        WidgetKind.Debt => new DebtWidget(c),
        _ => new WarningsWidget(c),
    };

    /// <summary>Loads data for every widget from real records. Nothing is invented: empty data shows empty states.</summary>
    private async Task FillAsync(IReadOnlyList<WidgetVm> widgets)
    {
        var t = WorkspaceContext.Today;
        var scope = Ctx.Scope;
        var options = Ctx.CashFlowOptions;
        var monthStart = new DateOnly(t.Year, t.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var balances = await Ctx.Investments.BalancesWithInvestmentsAsync(scope, t);
        HasAccounts = balances.Count > 0;
        var warnings = new List<WarningItem>();

        foreach (var w in widgets)
        {
            switch (w)
            {
                case NetWorthWidget nw:
                {
                    var r = NetWorth.Compute(balances.Select(b => new AccountBalance(b.Account, b.Balance)));
                    nw.NetWorth = r.NetWorth; nw.Assets = r.Assets; nw.Liabilities = r.Liabilities;
                    nw.Slices = [new DonutSlice("Assets", Math.Max(0, r.Assets), "Bp.Asset"), new DonutSlice("Owed", Math.Max(0, r.Liabilities), "Bp.Liability")];
                    break;
                }
                case MonthFlowWidget mf:
                {
                    var f = await Ctx.Ledger.CashFlowAsync(scope, monthStart, monthEnd, options);
                    mf.Income = f.Income;
                    mf.Spending = options.PersonalSpendingExcludesOthersShare ? f.PersonalSpending : f.GrossSpending;
                    mf.Net = f.Net(options);
                    mf.OthersShare = f.OthersShare;
                    mf.Month = MonthLabel;
                    break;
                }
                case SafeToSpendWidget st:
                {
                    var r = await Ctx.Planning.SafeToSpendAsync(scope, Ctx.Current, Ctx.Current.SafeToSpendBuffer, options);
                    st.Amount = r.Headline; st.PerDay = r.PerDay; st.Cash = r.CashAvailable; st.Period = $"Through {t.AddDays(r.Days - 1):MMM d}";
                    break;
                }
                case ForecastWidget fw:
                {
                    var f = await Ctx.Planning.ForecastAsync(scope, 60, Ctx.Current.LowBalanceThreshold);
                    fw.Series = [new LineSeries("Projected cash", f.Combined.Select(p => new ChartPoint(p.Date, p.Balance)).ToList(), "Bp.Projection", Dashed: true, Fill: true)];
                    fw.Threshold = f.Threshold;
                    fw.Warning = f.FirstBelowThreshold is DateOnly d ? $"Projected below {MoneyMath.Format(f.Threshold)} on {Fmt.Date(d)}" : null;
                    if (fw.Warning is not null) warnings.Add(new WarningItem($"Cash is projected to fall below your low-balance level on {Fmt.Date(f.FirstBelowThreshold!.Value)}.", "warning", "cashflow"));
                    break;
                }
                case UpcomingWidget uw:
                {
                    var occ = await Ctx.Planning.OccurrencesAsync(scope, t.AddDays(-14), t.AddDays(21));
                    var open = occ.Where(o => o.State is OccurrenceState.Upcoming or OccurrenceState.Overdue).ToList();
                    uw.Items = open.Take(6).Select(o => new UpcomingItem(Fmt.Date(o.DueDate), o.Schedule.Name, o.Schedule.SignedAmount, o.Schedule.SignedAmount > 0, o.State == OccurrenceState.Overdue)).ToList();
                    var overdue = open.Count(o => o.State == OccurrenceState.Overdue);
                    if (overdue > 0) warnings.Add(new WarningItem($"{overdue} scheduled item(s) are past due and not yet recorded as paid.", "negative", "cashflow"));
                    break;
                }
                case SpendingWidget sw:
                {
                    var cats = (await Ctx.Store.CategoriesAsync(scope, true)).ToDictionary(c => c.Id);
                    var usage = await Ctx.Store.SpendingByCategoryAsync(scope, monthStart, monthEnd, options.PersonalSpendingExcludesOthersShare);
                    var rolled = usage.GroupBy(u => u.CategoryId != Guid.Empty && cats.TryGetValue(u.CategoryId, out var c) && c.ParentId is Guid p ? p : u.CategoryId)
                        .Select(g => (Id: g.Key, Amount: g.Sum(x => x.Amount))).Where(x => x.Amount > 0).OrderByDescending(x => x.Amount).ToList();
                    var top = rolled.Take(6).ToList();
                    var other = rolled.Skip(6).Sum(x => x.Amount);
                    var max = rolled.Count == 0 ? 1 : rolled.Max(x => x.Amount);
                    var items = top.Select((x, i) => new LegendItem(x.Id == Guid.Empty ? "Uncategorized" : cats.TryGetValue(x.Id, out var c) ? c.Name : "Other", x.Amount, $"Bp.Chart.{i + 1}", (double)(x.Amount / max))).ToList();
                    if (other > 0) items.Add(new LegendItem("Everything else", other, "Bp.Chart.8", (double)(other / max)));
                    sw.Legend = items;
                    sw.Slices = items.Select(i => new DonutSlice(i.Name, i.Amount, i.BrushKey)).ToList();
                    sw.Total = rolled.Sum(x => x.Amount);
                    break;
                }
                case BudgetWidget bw:
                {
                    var budgets = await Ctx.PlanningStore.BudgetsAsync(scope);
                    bw.HasBudget = budgets.Count > 0;
                    if (budgets.Count == 0) break;
                    var v = await Ctx.Planning.EvaluateBudgetAsync(budgets[0], options);
                    bw.Name = budgets[0].Name;
                    bw.Items = v.Result.Lines.OrderByDescending(l => l.Status).ThenByDescending(l => l.PercentUsed).Take(5)
                        .Select(l => new BudgetItem(v.CategoryNames.GetValueOrDefault(l.CategoryId, "?"), l.Spent, l.Available, (double)Math.Min(1, l.PercentUsed),
                            l.Status == BudgetStatus.Over, l.Status == BudgetStatus.Warning)).ToList();
                    var over = v.Result.Lines.Count(l => l.Status == BudgetStatus.Over);
                    if (over > 0) warnings.Add(new WarningItem($"{over} budget categor{(over == 1 ? "y is" : "ies are")} over the limit this period.", "warning", "budgets"));
                    break;
                }
                case CashFlowTrendWidget cw:
                {
                    var months = await Ctx.Ledger.MonthlyCashFlowAsync(scope, monthStart.AddMonths(-5), monthEnd, options);
                    cw.Groups = Enumerable.Range(0, 6).Select(i =>
                    {
                        var m = monthStart.AddMonths(i - 5);
                        var f = months.FirstOrDefault(x => x.Year == m.Year && x.Month == m.Month)?.Summary;
                        return new BarGroup(m.ToString("MMM", CultureInfo.CurrentCulture),
                            [f?.Income ?? 0, f is null ? 0 : options.PersonalSpendingExcludesOthersShare ? f.PersonalSpending : f.GrossSpending]);
                    }).ToList();
                    break;
                }
                case GoalsWidget gw:
                {
                    var goals = (await Ctx.PlanningStore.GoalsAsync(scope)).Where(g => g.Status == GoalStatus.Active).Take(4).ToList();
                    var builtIns = goals.Count == 0 ? new Dictionary<string, decimal>() : await Ctx.Planning.BuiltInsAsync(scope, options);
                    var items = new List<GoalItem>();
                    foreach (var g in goals)
                    {
                        var (cur, _) = await Ctx.Planning.GoalCurrentAsync(g);
                        var e = GoalMath.Evaluate(g, cur, builtIns, t);
                        items.Add(new GoalItem(g.Name, cur, e.Target is decimal tg ? MoneyMath.Format(tg, whole: true) : "—", (double)e.Progress,
                            e.ProjectedDate is DateOnly pd ? $"Est. {pd:MMM yyyy}" : e.Error ?? ""));
                    }
                    gw.Items = items;
                    break;
                }
                case OwedWidget ow:
                {
                    var b = Receivables.Balances(await Ctx.Store.ReceivablesAsync(scope), await Ctx.Store.AllocationsAsync(scope));
                    ow.Total = b.Sum(x => Math.Max(0, x.Outstanding));
                    ow.People = b.Count(x => x.Outstanding > 0);
                    break;
                }
                case CreditUtilizationWidget cu:
                {
                    var cards = await Ctx.Debt.CardsAsync(scope);
                    var owed = cards.Sum(x => Math.Max(0, x.Owed));
                    var limit = cards.Sum(x => x.Limit ?? 0);
                    cu.Overall = Domain.Debt.CardMath.Utilization(owed, limit > 0 ? limit : null);
                    cu.Cards = cards.Select(x => new UtilizationItem(x.Account.Name, x.Owed, x.Limit is decimal l ? MoneyMath.Format(l, whole: true) : "no limit",
                        (double)Math.Min(1, x.Utilization), x.Utilization >= 0.3m)).ToList();
                    if (cu.Overall >= 0.5m) warnings.Add(new WarningItem($"Credit-card utilization is {MoneyMath.FormatPercent(cu.Overall, 0)}.", "warning", "cards"));
                    break;
                }
                case DebtWidget dw:
                {
                    var loans = await Ctx.Debt.LoansAsync(scope);
                    var cards = await Ctx.Debt.CardsAsync(scope);
                    var items = loans.Select(l => new DebtItem(l.Account.Name, l.Owed, (double)l.PaidOffFraction,
                            l.Remaining?.PayoffDate is DateOnly pd ? $"Paid off {pd:MMM yyyy}" : l.Terms is null ? "Add terms" : ""))
                        .Concat(cards.Where(x => x.Owed > 0).Select(x => new DebtItem(x.Account.Name, x.Owed, 0, "Credit card")))
                        .OrderByDescending(i => i.Owed).ToList();
                    dw.Items = items;
                    dw.Total = items.Sum(i => Math.Max(0, i.Owed));
                    break;
                }
                case RecentWidget rw:
                {
                    var page = await Ctx.Store.QueryAsync(new TransactionQuery { Scope = scope, Limit = 7 });
                    rw.Rows = page.Rows.Select(r => new RecentRowVm(Fmt.Date(r.Date), r.Payee ?? r.CategoryLabel, r.CategoryLabel, r.Amount, r.Amount > 0, r.Kind == TransactionKind.Transfer)).ToList();
                    break;
                }
            }
        }

        var uncategorized = (await Ctx.Store.QueryAsync(new TransactionQuery { Scope = scope, UncategorizedOnly = true, From = monthStart.AddMonths(-2), Limit = 1 })).TotalCount;
        if (uncategorized > 0) warnings.Add(new WarningItem($"{uncategorized} recent transaction(s) have no category, so budgets may understate spending.", "info", "transactions"));
        var negativeCash = balances.Where(b => b.Account.Type.IsLiquid() && b.Balance < 0).ToList();
        foreach (var n in negativeCash) warnings.Add(new WarningItem($"{n.Account.Name} has a negative balance ({MoneyMath.Format(n.Balance)}).", "negative", "accounts"));
        if (Ctx.Current.LastBackupUtc is null && balances.Count > 0 && !Ctx.IsDemo)
            warnings.Add(new WarningItem("You haven't made a backup yet. Workspaces exist only on this computer until you back them up.", "warning", "settings:backup"));
        foreach (var w in widgets.OfType<WarningsWidget>()) w.Items = warnings;
    }

    // ---------------- Customization ----------------

    [RelayCommand] private void ToggleCustomize() => Customizing = !Customizing;

    [RelayCommand]
    private async Task MoveAsync(WidgetVm w)
    {
        var i = Widgets.IndexOf(w);
        if (i > 0) { Widgets.Move(i, i - 1); RebuildVisible(); await SaveAsync(); }
    }

    [RelayCommand]
    private async Task MoveDownAsync(WidgetVm w)
    {
        var i = Widgets.IndexOf(w);
        if (i >= 0 && i < Widgets.Count - 1) { Widgets.Move(i, i + 1); RebuildVisible(); await SaveAsync(); }
    }

    [RelayCommand]
    private async Task ResizeAsync(WidgetVm w)
    {
        w.Config = w.Config with { Size = w.Config.Size switch { WidgetSize.Small => WidgetSize.Medium, WidgetSize.Medium => WidgetSize.Large, _ => WidgetSize.Small } };
        RebuildVisible();
        await SaveAsync();
    }

    [RelayCommand]
    private async Task HideAsync(WidgetVm w)
    {
        w.Config = w.Config with { Visible = false };
        RebuildVisible();
        await SaveAsync();
    }

    [RelayCommand]
    private async Task ShowWidgetAsync(WidgetKind kind)
    {
        var w = Widgets.FirstOrDefault(x => x.Config.Kind == kind);
        if (w is null) return;
        w.Config = w.Config with { Visible = true };
        RebuildVisible();
        await SaveAsync();
    }

    [RelayCommand]
    private async Task ToggleChartAsync(WidgetVm w)
    {
        w.Config = w.Config with { Chart = w.Config.Chart == "donut" ? "bars" : "donut" };
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        var json = JsonSerializer.Serialize(Widgets.Select(x => x.Config).ToList(), Json);
        var id = _layoutId ?? Guid.CreateVersion7();
        var name = ActiveLayout?.Name ?? "My layout";
        await Ctx.PlanningStore.SaveLayoutAsync(new DashboardLayout(id, Ctx.ScopeKey, name, json, true));
        _layoutId = id;
        _switching = true;
        Layouts = await Ctx.PlanningStore.LayoutsAsync(Ctx.ScopeKey);
        ActiveLayout = Layouts.FirstOrDefault(l => l.Id == id);
        _switching = false;
    }

    [RelayCommand]
    private async Task SaveAsNewLayoutAsync()
    {
        var dlg = new TextPromptDialog("Save layout as", "Layout name", "Layout " + (Layouts.Count + 1));
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        var json = JsonSerializer.Serialize(Widgets.Select(x => x.Config).ToList(), Json);
        var layout = new DashboardLayout(Guid.CreateVersion7(), Ctx.ScopeKey, dlg.Value.Trim(), json, true);
        await Ctx.PlanningStore.SaveLayoutAsync(layout);
        _layoutId = layout.Id;
        _switching = true;
        Layouts = await Ctx.PlanningStore.LayoutsAsync(Ctx.ScopeKey);
        ActiveLayout = Layouts.FirstOrDefault(l => l.Id == layout.Id);
        _switching = false;
    }

    private async Task SwitchLayoutAsync(DashboardLayout layout)
    {
        await Ctx.PlanningStore.SaveLayoutAsync(layout with { IsActive = true });
        _layoutId = layout.Id;
        await BuildAsync(Parse(layout.LayoutJson));
    }

    [RelayCommand]
    private async Task RestoreDefaultAsync()
    {
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog("Restore the default layout?", "The current layout's widget order and sizes are replaced with the defaults.", "Restore"))) return;
        await BuildAsync(DefaultLayout);
        await SaveAsync();
    }

    [RelayCommand]
    private async Task DeleteLayoutAsync()
    {
        if (ActiveLayout is null || Layouts.Count <= 1) { Ctx.Main.ShowToast("Keep at least one layout."); return; }
        await Ctx.PlanningStore.DeleteLayoutAsync(ActiveLayout.Id);
        _layoutId = null;
        await RefreshAsync();
    }

    /// <summary>Navigates to a page; "page:parameter" passes a parameter (for example "settings:backup").</summary>
    [RelayCommand]
    private void Go(string key)
    {
        var parts = key.Split(':', 2);
        Shell.Navigate(parts[0], parts.Length > 1 ? parts[1] : null);
    }
}
