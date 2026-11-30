// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.PublicData;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Debt;

public sealed record LoanRowVm(LoanOverview O)
{
    public string Name => O.Account.Name;
    public string Lender => O.Terms?.Lender ?? O.Account.Institution ?? O.Account.Type.DisplayName();
    public decimal Owed => O.Owed;
    public string AprText => O.Terms is null ? "Add terms" : MoneyMath.FormatPercent(O.Terms.Apr, 2) + " APR";
    public string PaymentText => O.Terms is null ? "" : $"{MoneyMath.Format(O.Terms.ScheduledPayment)}/mo";
    public string PayoffText => O.Remaining?.PayoffDate is DateOnly d ? $"Paid off {d:MMM yyyy}" : O.Remaining?.PaymentTooLow == true ? "Payment doesn't cover interest" : "";
    public string RemainingInterest => O.Remaining is null ? "" : $"{MoneyMath.Format(O.Remaining.TotalInterest)} interest remaining (estimate)";
    public double Progress => (double)O.PaidOffFraction;
    public bool HasTerms => O.Terms is not null;
}

public sealed record AmortRowVm(AmortizationRow R)
{
    public string Date => R.Date.ToString("MMM yyyy", CultureInfo.CurrentCulture);
    public int Number => R.Number;
    public decimal Payment => R.Payment + R.Extra;
    public decimal Interest => R.Interest;
    public decimal Principal => R.Principal + R.Extra;
    public decimal Balance => R.Balance;
}

public sealed record TermRowVm(int Months, decimal Payment, decimal TotalInterest, decimal TotalCost)
{
    public string Term => Months % 12 == 0 ? $"{Months / 12} years ({Months} mo)" : $"{Months} months";
}

public sealed record DebtPlanRowVm(string Name, string Payoff, decimal Interest);

public sealed partial class BenchmarkRowVm(BenchmarkView v, Func<BenchmarkRowVm, Task> save) : ObservableObject
{
    public BenchmarkView View { get; } = v;
    public string Name => View.Definition.Name;
    public string Published => View.Cached?.LatestValue is decimal x ? $"{x:0.00}%" : "—";
    public string Source => View.Cached?.LatestDate is DateOnly d ? $"{View.Definition.Description} Published {d:MMM d, yyyy}; downloaded {View.Cached.RetrievedUtc?.LocalDateTime:MMM d h:mm tt}." : View.Definition.Description;
    public string Status => View.Status;
    public bool IsStale => View.IsStale;
    public string EffectiveText => View.Effective is decimal e ? $"{e:0.00#}%" + (View.UsingOverride ? " (your value)" : " (published average)") : "No value";
    [ObservableProperty] public partial string OverrideText { get; set; } = v.Override?.Value.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
    [RelayCommand] private Task SaveAsync() => save(this);
}

public sealed partial class LoansViewModel : WorkspacePageViewModel
{
    public LoansViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell)
    {
        CalcStart = WorkspaceContext.Today.AddMonths(1);
        _ = RefreshAsync();
    }

    public override string Title => "Loans & Financing";
    private DateOnly CalcStart { get; }

    [ObservableProperty] public partial string Tab { get; set; } = "loans";
    [ObservableProperty] public partial IReadOnlyList<LoanRowVm> Loans { get; set; } = [];
    [ObservableProperty] public partial LoanRowVm? Selected { get; set; }
    [ObservableProperty] public partial decimal TotalOwed { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    // Selected loan
    [ObservableProperty] public partial IReadOnlyList<AmortRowVm> Schedule { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LineSeries> BalanceChart { get; set; } = [];
    [ObservableProperty] public partial string ExtraMonthly { get; set; } = "0";
    [ObservableProperty] public partial string ExtraLump { get; set; } = "0";
    [ObservableProperty] public partial string? ExtraResult { get; set; }
    [ObservableProperty] public partial string RefiApr { get; set; } = "";
    [ObservableProperty] public partial string RefiTerm { get; set; } = "360";
    [ObservableProperty] public partial string RefiFees { get; set; } = "0";
    [ObservableProperty] public partial bool RefiRollFees { get; set; }
    [ObservableProperty] public partial string? RefiResult { get; set; }

    // Calculators
    [ObservableProperty] public partial string CalcPrincipal { get; set; } = "30000";
    [ObservableProperty] public partial string CalcApr { get; set; } = "7";
    [ObservableProperty] public partial string CalcTerm { get; set; } = "60";
    [ObservableProperty] public partial IReadOnlyList<TermRowVm> TermOptions { get; set; } = [];
    [ObservableProperty] public partial string? CalcResult { get; set; }
    [ObservableProperty] public partial string AffIncome { get; set; } = "";
    [ObservableProperty] public partial string AffDti { get; set; } = "36";
    [ObservableProperty] public partial string AffDebts { get; set; } = "0";
    [ObservableProperty] public partial string AffCap { get; set; } = "";
    [ObservableProperty] public partial string AffApr { get; set; } = "";
    [ObservableProperty] public partial string AffTerm { get; set; } = "360";
    [ObservableProperty] public partial string AffDown { get; set; } = "0";
    [ObservableProperty] public partial string AffCosts { get; set; } = "0";
    [ObservableProperty] public partial IReadOnlyList<string> AffResult { get; set; } = [];
    [ObservableProperty] public partial string? AffHeadline { get; set; }
    [ObservableProperty] public partial string TcoPrice { get; set; } = "35000";
    [ObservableProperty] public partial string TcoDown { get; set; } = "5000";
    [ObservableProperty] public partial string TcoFees { get; set; } = "1500";
    [ObservableProperty] public partial string TcoApr { get; set; } = "";
    [ObservableProperty] public partial string TcoTerm { get; set; } = "60";
    [ObservableProperty] public partial string TcoMonthly { get; set; } = "200";
    [ObservableProperty] public partial string? TcoResult { get; set; }

    // Payoff planner
    [ObservableProperty] public partial string PlanBudget { get; set; } = "";
    [ObservableProperty] public partial PayoffStrategy PlanStrategy { get; set; } = PayoffStrategy.Avalanche;
    [ObservableProperty] public partial IReadOnlyList<DebtPlanRowVm> PlanRows { get; set; } = [];
    [ObservableProperty] public partial string? PlanSummary { get; set; }
    [ObservableProperty] public partial IReadOnlyList<LineSeries> PlanChart { get; set; } = [];
    public PayoffStrategy[] Strategies { get; } = [PayoffStrategy.Avalanche, PayoffStrategy.Snowball];

    // Benchmarks
    [ObservableProperty] public partial IReadOnlyList<BenchmarkRowVm> Benchmarks { get; set; } = [];
    [ObservableProperty] public partial bool PublicDataEnabled { get; set; }
    [ObservableProperty] public partial string? RefreshStatus { get; set; }

    partial void OnSelectedChanged(LoanRowVm? value) => LoadDetail(value);

    protected override async Task LoadAsync()
    {
        var loans = await Ctx.Debt.LoansAsync(Ctx.Scope);
        Loans = loans.Select(l => new LoanRowVm(l)).ToList();
        IsEmpty = Loans.Count == 0;
        TotalOwed = loans.Sum(l => Math.Max(0, l.Owed));
        Selected = Loans.FirstOrDefault(l => l.O.Account.Id == Selected?.O.Account.Id) ?? Loans.FirstOrDefault();
        await LoadBenchmarksAsync();
        var eff = Benchmarks.FirstOrDefault(b => b.View.Definition.Code == "MORTGAGE30US")?.View.Effective;
        if (string.IsNullOrEmpty(AffApr)) AffApr = (eff ?? 7m).ToString("0.##", CultureInfo.InvariantCulture);
        var auto = Benchmarks.FirstOrDefault(b => b.View.Definition.Code == "TERMCBAUTO48NS")?.View.Effective;
        if (string.IsNullOrEmpty(TcoApr)) TcoApr = (auto ?? 7.5m).ToString("0.##", CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(AffIncome))
        {
            var avg = await Ctx.Planning.AveragesAsync(Ctx.Scope, Ctx.CashFlowOptions);
            AffIncome = avg.Income > 0 ? avg.Income.ToString("0", CultureInfo.InvariantCulture) : "";
            var debts = (await Ctx.PlanningStore.SchedulesAsync(Ctx.Scope)).Where(s => s.Kind == Domain.Planning.ScheduleKind.DebtPayment).Sum(s => s.Amount * s.Rule.PerMonth);
            AffDebts = MoneyMath.Round(debts).ToString("0", CultureInfo.InvariantCulture);
        }
        if (string.IsNullOrEmpty(PlanBudget))
        {
            var cards = await Ctx.Debt.CardsAsync(Ctx.Scope);
            var minimums = cards.Sum(c => c.Terms?.MinimumPaymentDue ?? Math.Min(c.Owed, (c.Terms?.MinimumRule ?? new MinimumPaymentRule()).For(c.Owed, 0))) +
                           loans.Sum(l => l.Terms?.ScheduledPayment ?? 0);
            PlanBudget = Math.Ceiling(minimums * 1.2m).ToString("0", CultureInfo.InvariantCulture);
        }
        Calculate();
    }

    private void LoadDetail(LoanRowVm? row)
    {
        Schedule = [];
        BalanceChart = [];
        ExtraResult = RefiResult = null;
        if (row?.O.Remaining is not { } r) return;
        Schedule = r.Rows.Select(x => new AmortRowVm(x)).ToList();
        BalanceChart = [new LineSeries("Projected balance", r.Rows.Select(x => new ChartPoint(x.Date, x.Balance)).Prepend(new ChartPoint(WorkspaceContext.Today, row.Owed)).ToList(), "Bp.Liability", Dashed: true)];
        RefiApr = Math.Max(0, row.O.Terms!.Apr * 100m - 1m).ToString("0.##", CultureInfo.InvariantCulture);
        RefiTerm = Math.Max(12, r.Months).ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand] private void ShowTab(string tab) => Tab = tab;

    [RelayCommand]
    private void SimulateExtra()
    {
        if (Selected?.O is not { Terms: { } t, Remaining: { } baseline } o) return;
        var monthly = MoneyMath.ParseUserAmount(ExtraMonthly) ?? 0;
        var lump = MoneyMath.ParseUserAmount(ExtraLump) ?? 0;
        if (monthly < 0 || lump < 0) { ExtraResult = "Enter amounts of zero or more."; return; }
        var next = DebtService.NextPaymentDate(t, WorkspaceContext.Today);
        var s = LoanMath.Schedule(o.Owed, t.Apr, t.ScheduledPayment, next, monthly, lump > 0 ? new Dictionary<int, decimal> { [1] = lump } : null);
        ExtraResult = $"Paid off {s.PayoffDate:MMM yyyy} instead of {baseline.PayoffDate:MMM yyyy} ({baseline.Months - s.Months} fewer payments). " +
                      $"Interest saved ≈ {MoneyMath.Format(baseline.TotalInterest - s.TotalInterest)}. Estimate only; check your lender applies extra payments to principal.";
        BalanceChart =
        [
            new LineSeries("Current plan", baseline.Rows.Select(x => new ChartPoint(x.Date, x.Balance)).ToList(), "Bp.Liability", Dashed: true),
            new LineSeries("With extra payments", s.Rows.Select(x => new ChartPoint(x.Date, x.Balance)).ToList(), "Bp.Positive", Dashed: true),
        ];
    }

    [RelayCommand]
    private void CompareRefinance()
    {
        if (Selected?.O is not { Terms: { } t } o) return;
        if (!decimal.TryParse(RefiApr, NumberStyles.Number, CultureInfo.InvariantCulture, out var apr) || !int.TryParse(RefiTerm, NumberStyles.Integer, CultureInfo.InvariantCulture, out var term) || term is < 1 or > 600)
        {
            RefiResult = "Enter the new APR (%) and term (months).";
            return;
        }
        var fees = MoneyMath.ParseUserAmount(RefiFees) ?? 0;
        var r = LoanMath.Refinance(o.Owed, t.Apr, t.ScheduledPayment, apr / 100m, term, fees, RefiRollFees, DebtService.NextPaymentDate(t, WorkspaceContext.Today));
        RefiResult = $"New payment {MoneyMath.Format(r.NewPayment)} vs {MoneyMath.Format(r.CurrentPayment)} ({MoneyMath.Format(r.MonthlySavings, showPlus: true)}/mo saved). " +
                     $"Remaining interest {MoneyMath.Format(r.NewTotalInterest)} vs {MoneyMath.Format(r.CurrentRemainingInterest)}; fees {MoneyMath.Format(r.Fees)}. " +
                     (r.LifetimeCostDifference < 0 ? $"Lower total cost by {MoneyMath.Format(-r.LifetimeCostDifference)}. " : $"Higher total cost by {MoneyMath.Format(r.LifetimeCostDifference)}. ") +
                     (r.BreakEvenMonths is int b ? (RefiRollFees ? "Fees are rolled into the loan. " : $"Fees recovered after about {b} month(s). ") : "Monthly payment doesn't fall, so fees are never recovered from savings. ") +
                     "Based on your assumptions; not a loan offer.";
    }

    [RelayCommand]
    private void Calculate()
    {
        CalcResult = null;
        var p = MoneyMath.ParseUserAmount(CalcPrincipal);
        if (p is null or <= 0 || !decimal.TryParse(CalcApr, NumberStyles.Number, CultureInfo.InvariantCulture, out var apr) || !int.TryParse(CalcTerm, NumberStyles.Integer, CultureInfo.InvariantCulture, out var term) || term is < 1 or > 600)
        {
            CalcResult = "Enter an amount, APR (%) and term (months).";
            return;
        }
        var pay = LoanMath.Payment(p.Value, apr / 100m, term);
        var s = LoanMath.Schedule(p.Value, apr / 100m, pay, CalcStart);
        CalcResult = $"{MoneyMath.Format(pay)}/month · total interest {MoneyMath.Format(s.TotalInterest)} · total paid {MoneyMath.Format(s.TotalPaid)}";
        var terms = new[] { 36, 48, 60, 72, 84, 120, 180, 240, 360 }.Where(m => m <= Math.Max(term * 2, 84) && m >= Math.Min(term / 2, 36)).Append(term).Distinct().OrderBy(m => m);
        TermOptions = LoanMath.CompareTerms(p.Value, apr / 100m, terms, CalcStart).Select(t => new TermRowVm(t.Months, t.Payment, t.TotalInterest, t.TotalCost)).ToList();
    }

    [RelayCommand]
    private void CalculateAffordability()
    {
        static decimal N(string s) => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var income = MoneyMath.ParseUserAmount(AffIncome);
        if (income is null or <= 0) { AffHeadline = "Enter gross monthly income."; AffResult = []; return; }
        if (!int.TryParse(AffTerm, NumberStyles.Integer, CultureInfo.InvariantCulture, out var term) || term is < 1 or > 600) { AffHeadline = "Enter a term in months."; return; }
        var a = LoanMath.FromIncome(income.Value, N(AffDti) / 100m, MoneyMath.ParseUserAmount(AffDebts) ?? 0, MoneyMath.ParseUserAmount(AffCap), N(AffApr) / 100m, term,
            MoneyMath.ParseUserAmount(AffDown) ?? 0, MoneyMath.ParseUserAmount(AffCosts) ?? 0);
        AffHeadline = $"Up to about {MoneyMath.Format(a.MaxLoan, whole: true)} borrowed ({MoneyMath.Format(a.MaxPriceWithDownPayment, whole: true)} with your down payment), at {MoneyMath.Format(a.MaxMonthlyPayment)}/month.";
        AffResult = a.Explanation;
    }

    [RelayCommand]
    private void CalculateOwnership()
    {
        static decimal N(string s) => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
        if (!int.TryParse(TcoTerm, NumberStyles.Integer, CultureInfo.InvariantCulture, out var term) || term is < 1 or > 600) { TcoResult = "Enter a term in months."; return; }
        var c = LoanMath.TotalCostOfOwnership(MoneyMath.ParseUserAmount(TcoPrice) ?? 0, MoneyMath.ParseUserAmount(TcoDown) ?? 0, MoneyMath.ParseUserAmount(TcoFees) ?? 0,
            N(TcoApr) / 100m, term, MoneyMath.ParseUserAmount(TcoMonthly) ?? 0, CalcStart);
        TcoResult = $"Loan {MoneyMath.Format(c.LoanAmount)} at {MoneyMath.Format(c.MonthlyPayment)}/month plus {MoneyMath.Format(c.MonthlyOtherCosts)} running costs = {MoneyMath.Format(c.MonthlyTotal)}/month. " +
                    $"Over {term} months: {MoneyMath.Format(c.TotalCostOverTerm)} in total, including {MoneyMath.Format(c.TotalInterest)} interest. Estimate only.";
    }

    [RelayCommand]
    private async Task PlanPayoffAsync()
    {
        var budget = MoneyMath.ParseUserAmount(PlanBudget);
        if (budget is null or <= 0) { PlanSummary = "Enter a monthly amount for debt payments."; return; }
        var cards = await Ctx.Debt.CardsAsync(Ctx.Scope);
        var loans = await Ctx.Debt.LoansAsync(Ctx.Scope);
        var t = WorkspaceContext.Today;
        var debts = cards.Where(c => c.Owed > 0).Select(c =>
            {
                var apr = c.Terms?.AprOn(t) ?? 0;
                var min = c.Terms?.MinimumPaymentDue ?? (c.Terms?.MinimumRule ?? new MinimumPaymentRule()).For(c.Owed, CardMath.MonthlyInterestEstimate(c.Owed, apr));
                return new DebtInput(c.Account.Id, c.Account.Name, c.Owed, apr, min);
            })
            .Concat(loans.Where(l => l.Owed > 0 && l.Terms is not null).Select(l => new DebtInput(l.Account.Id, l.Account.Name, l.Owed, l.Terms!.Apr, l.Terms.ScheduledPayment)))
            .ToList();
        if (debts.Count == 0) { PlanSummary = "No card or loan balances with terms to plan for."; PlanRows = []; return; }
        var plan = DebtPlanner.Plan(debts, budget.Value, PlanStrategy);
        if (plan.BudgetBelowMinimums)
        {
            PlanSummary = $"{MoneyMath.Format(budget.Value)} doesn't cover the minimum payments ({MoneyMath.Format(debts.Sum(d => d.MinimumPayment))}) and interest.";
            PlanRows = [];
            PlanChart = [];
            return;
        }
        var other = DebtPlanner.Plan(debts, budget.Value, PlanStrategy == PayoffStrategy.Avalanche ? PayoffStrategy.Snowball : PayoffStrategy.Avalanche);
        PlanSummary = plan.MonthsToDebtFree is int m
            ? $"Debt-free in about {m} months ({t.AddMonths(m):MMM yyyy}), paying ≈ {MoneyMath.Format(plan.TotalInterest)} interest. " +
              $"{(other.TotalInterest > plan.TotalInterest ? $"{MoneyMath.Format(other.TotalInterest - plan.TotalInterest)} less interest than {other.Strategy}." : other.TotalInterest < plan.TotalInterest ? $"{other.Strategy} would save {MoneyMath.Format(plan.TotalInterest - other.TotalInterest)} more interest, but {PlanStrategy} pays smaller balances off sooner." : "")} " +
              "Card interest is estimated monthly; actual issuer calculations differ slightly."
            : "Not paid off within 50 years at this amount.";
        PlanRows = plan.Items.OrderBy(i => i.PayoffMonth ?? int.MaxValue)
            .Select(i => new DebtPlanRowVm(i.Name, i.PayoffMonth is int pm ? $"{t.AddMonths(pm):MMM yyyy} (month {pm})" : "—", i.InterestPaid)).ToList();
        PlanChart = [new LineSeries("Total owed", plan.Timeline.Select(x => new ChartPoint(t.AddMonths(x.Month), x.TotalBalance)).Prepend(new ChartPoint(t, debts.Sum(d => d.Balance))).ToList(), "Bp.Liability", Dashed: true)];
    }

    // ---------------- Loans: terms & payments ----------------

    [RelayCommand]
    private async Task EditTermsAsync()
    {
        if (Selected is null) return;
        var dlg = new LoanTermsDialog(Selected.O.Account, Selected.O.Terms, Selected.Owed);
        if (await Ctx.Main.ShowDialogAsync(dlg) && dlg.Result is not null) { await Ctx.Debt.Store.SaveLoanAsync(dlg.Result); await RefreshAsync(); }
    }

    [RelayCommand]
    private async Task RecordPaymentAsync()
    {
        if (Selected?.O is not { Terms: { } t } o) { Ctx.Main.ShowToast("Add the loan's terms first."); return; }
        var accounts = (await Ctx.Store.AccountsAsync(ProfileScope.Single(o.Account.ProfileId))).Where(a => a.Type.IsLiquid()).ToList();
        if (accounts.Count == 0) { Ctx.Main.ShowToast("Add a checking or savings account to pay from."); return; }
        var interest = MoneyMath.Round(o.Owed * LoanMath.MonthlyRate(t.Apr));
        var dlg = new LoanPaymentDialog(o.Account.Name, accounts.Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList(),
            t.ScheduledPayment + t.EscrowMonthly, interest, t.EscrowMonthly);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        try
        {
            var (principal, i, e) = await Ctx.Debt.RecordLoanPaymentAsync(o.Account.Id, dlg.Account!.Id!.Value, dlg.SelectedDate, dlg.Total, dlg.Interest, dlg.Escrow);
            Ctx.NotifyDataChanged();
            Ctx.Main.ShowToast($"Recorded: {MoneyMath.Format(principal)} principal (transfer), {MoneyMath.Format(i)} interest{(e > 0 ? $", {MoneyMath.Format(e)} escrow" : "")}.");
        }
        catch (ValidationException ex) { Ctx.Main.ShowToast(string.Join(" ", ex.Errors)); }
    }

    [RelayCommand] private void AddLoan() => Shell.Navigate("accounts");

    // ---------------- Benchmarks ----------------

    private async Task LoadBenchmarksAsync()
    {
        PublicDataEnabled = Ctx.Current.PublicDataEnabled;
        var views = await Ctx.PublicData.ViewsAsync(Ctx.Current.PublicDataStaleDays);
        Benchmarks = views.Select(v => new BenchmarkRowVm(v, SaveOverrideAsync)).ToList();
    }

    private async Task SaveOverrideAsync(BenchmarkRowVm row)
    {
        decimal? value = null;
        if (!string.IsNullOrWhiteSpace(row.OverrideText))
        {
            if (!decimal.TryParse(row.OverrideText, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v is < 0 or > 100)
            {
                Ctx.Main.ShowToast("Enter a rate between 0 and 100 (%), or clear the box to use the published value.");
                return;
            }
            value = v;
        }
        await Ctx.PublicStore.SetAssumptionAsync(row.View.Definition.AssumptionKey, value, value is null ? null : "Entered manually");
        Ctx.Main.ShowToast(value is null ? "Using the published average again." : "Your rate is saved and will be used instead of the published average. Refreshes never overwrite it.");
        await LoadBenchmarksAsync();
    }

    [RelayCommand]
    private async Task RefreshBenchmarksAsync()
    {
        if (!Ctx.Current.PublicDataEnabled) { RefreshStatus = "Public data downloads are turned off. Turn them on below to refresh."; return; }
        RefreshStatus = "Refreshing…";
        var (updated, failed, errors) = await Ctx.PublicData.RefreshAsync(force: true, CancellationToken.None);
        await LoadBenchmarksAsync();
        RefreshStatus = failed == 0 ? $"Updated {updated} series." : $"Updated {updated}; {failed} could not be refreshed. Cached values are still shown. {errors.FirstOrDefault()}";
    }

    [RelayCommand]
    private async Task TogglePublicDataAsync()
    {
        var enable = !Ctx.Current.PublicDataEnabled;
        await Ctx.UpdateSettingsAsync(s => s with { PublicDataEnabled = enable });
        PublicDataEnabled = enable;
        RefreshStatus = enable ? "Turned on. Only public series names (like MORTGAGE30US) are sent to FRED; nothing about you or your finances." : "Turned off. Cached values remain available offline.";
        if (enable) await RefreshBenchmarksAsync();
    }
}

public sealed partial class LoanTermsDialog : DialogViewModel
{
    private readonly Account _account;

    public LoanTermsDialog(Account account, LoanTerms? t, decimal owed)
    {
        _account = account;
        Lender = t?.Lender ?? account.Institution ?? "";
        Principal = (t?.OriginalPrincipal ?? Math.Max(0, owed)).ToString("0.00", CultureInfo.InvariantCulture);
        Apr = t is null ? "" : (t.Apr * 100m).ToString("0.###", CultureInfo.InvariantCulture);
        Term = (t?.TermMonths ?? 60).ToString(CultureInfo.InvariantCulture);
        Origination = (t?.OriginationDate ?? account.OpeningDate).ToDateTime(TimeOnly.MinValue);
        FirstPayment = (t?.FirstPaymentDate ?? account.OpeningDate.AddMonths(1)).ToDateTime(TimeOnly.MinValue);
        Payment = t?.ScheduledPayment.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        Escrow = (t?.EscrowMonthly ?? 0).ToString("0.00", CultureInfo.InvariantCulture);
        Fees = (t?.Fees ?? 0).ToString("0.00", CultureInfo.InvariantCulture);
        Notes = t?.Notes ?? "";
    }

    public override string Title => $"{_account.Name} terms";
    public override double DialogWidth => 560;
    public LoanTerms? Result { get; private set; }
    [ObservableProperty] public partial string Lender { get; set; }
    [ObservableProperty] public partial string Principal { get; set; }
    [ObservableProperty] public partial string Apr { get; set; }
    [ObservableProperty] public partial string Term { get; set; }
    [ObservableProperty] public partial DateTime? Origination { get; set; }
    [ObservableProperty] public partial DateTime? FirstPayment { get; set; }
    [ObservableProperty] public partial string Payment { get; set; }
    [ObservableProperty] public partial string Escrow { get; set; }
    [ObservableProperty] public partial string Fees { get; set; }
    [ObservableProperty] public partial string Notes { get; set; }

    [RelayCommand]
    private void ComputePayment()
    {
        if (MoneyMath.ParseUserAmount(Principal) is decimal p && decimal.TryParse(Apr, NumberStyles.Number, CultureInfo.InvariantCulture, out var a)
            && int.TryParse(Term, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m > 0)
            Payment = LoanMath.Payment(p, a / 100m, m).ToString("0.00", CultureInfo.InvariantCulture);
        else Error = "Enter the amount, APR and term first.";
    }

    [RelayCommand]
    private void Save()
    {
        Error = null;
        if (!decimal.TryParse(Apr, NumberStyles.Number, CultureInfo.InvariantCulture, out var apr)) { Error = "Enter the APR as a percentage, e.g. 6.5."; return; }
        if (!int.TryParse(Term, NumberStyles.Integer, CultureInfo.InvariantCulture, out var term)) { Error = "Enter the term in months."; return; }
        var l = new LoanTerms(_account.Id, string.IsNullOrWhiteSpace(Lender) ? null : Lender.Trim(), MoneyMath.ParseUserAmount(Principal) ?? 0, apr / 100m, term,
            DateOnly.FromDateTime(Origination ?? DateTime.Today), DateOnly.FromDateTime(FirstPayment ?? DateTime.Today), MoneyMath.ParseUserAmount(Payment) ?? 0,
            MoneyMath.ParseUserAmount(Escrow) ?? 0, MoneyMath.ParseUserAmount(Fees) ?? 0, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
        var errors = DebtService.Validate(l);
        if (errors.Count > 0) { Error = string.Join(" ", errors); return; }
        Result = l;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class LoanPaymentDialog : DialogViewModel
{
    private readonly string _name;

    public LoanPaymentDialog(string name, IReadOnlyList<AccountOption> accounts, decimal total, decimal interest, decimal escrow)
    {
        _name = name;
        Accounts = accounts;
        Account = accounts[0];
        TotalText = total.ToString("0.00", CultureInfo.InvariantCulture);
        InterestText = interest.ToString("0.00", CultureInfo.InvariantCulture);
        EscrowText = escrow.ToString("0.00", CultureInfo.InvariantCulture);
        Date = DateTime.Today;
    }

    public override string Title => $"Record payment: {_name}";
    public IReadOnlyList<AccountOption> Accounts { get; }
    public string Explanation => "The principal part is recorded as a transfer into the loan (it reduces what you owe and is not spending). Interest and escrow are recorded as expenses. Use the interest figure from your statement if it differs from the estimate.";
    [ObservableProperty] public partial AccountOption? Account { get; set; }
    [ObservableProperty] public partial string TotalText { get; set; }
    [ObservableProperty] public partial string InterestText { get; set; }
    [ObservableProperty] public partial string EscrowText { get; set; }
    [ObservableProperty] public partial DateTime? Date { get; set; }
    public decimal Total { get; private set; }
    public decimal? Interest { get; private set; }
    public decimal Escrow { get; private set; }
    public DateOnly SelectedDate => DateOnly.FromDateTime(Date ?? DateTime.Today);

    [RelayCommand]
    private void Save()
    {
        var t = MoneyMath.ParseUserAmount(TotalText);
        var i = MoneyMath.ParseUserAmount(InterestText);
        var e = MoneyMath.ParseUserAmount(EscrowText) ?? 0;
        if (t is null or <= 0 || i is null or < 0 || e < 0) { Error = "Enter the total paid, the interest portion and any escrow."; return; }
        Total = t.Value; Interest = i; Escrow = e;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}
