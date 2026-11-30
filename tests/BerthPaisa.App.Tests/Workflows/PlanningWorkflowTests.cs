// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Budgets;
using BerthPaisa.App.ViewModels.CashFlow;
using BerthPaisa.App.ViewModels.Dashboard;
using BerthPaisa.App.ViewModels.Goals;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Planning;

namespace BerthPaisa.App.Tests.Workflows;

public class PlanningWorkflowTests
{
    private static T Open<T>(ShellViewModel shell, string key) where T : PageViewModel
    {
        shell.Navigate(key);
        UiHarness.WaitUntil(() => shell.CurrentPage is T { IsLoading: false }, what: key);
        return (T)shell.CurrentPage!;
    }

    private static void AddTx(ShellViewModel shell, string account, string mode, string amount, string payee, string category, DateTime? date = null)
    {
        var tx = LedgerWorkflowTests.OpenTransactions(shell);
        var ed = LedgerWorkflowTests.NewTx(tx);
        ed.SetModeCommand.Execute(mode);
        ed.AmountText = amount;
        ed.Account = ed.Accounts.First(a => a.Name == account);
        ed.Payee = payee;
        ed.Category = ed.Categories.First(c => c.Name == category);
        if (date is not null) ed.Date = date;
        ed.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.Editor is null, what: "tx saved");
    }

    [AvaloniaFact]
    public void Budget_schedules_safe_to_spend_goals_and_dashboard_customization()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        LedgerWorkflowTests.AddAccount(h, shell, "Checking", AccountType.Checking, "3000");
        LedgerWorkflowTests.AddAccount(h, shell, "Card", AccountType.CreditCard, "0", "5000");
        var lastMonth = DateTime.Today.AddMonths(-1);
        AddTx(shell, "Checking", "expense", "420", "Grocer", "Groceries", new DateTime(lastMonth.Year, lastMonth.Month, 10));
        AddTx(shell, "Card", "expense", "180", "Bistro", "Dining out", new DateTime(lastMonth.Year, lastMonth.Month, 12));
        AddTx(shell, "Card", "expense", "65", "Cafe", "Dining out");

        // ---- Budget ----
        var budgets = Open<BudgetsViewModel>(shell, "budgets");
        Assert.True(budgets.IsEmpty);
        h.Screenshot("30-budgets-empty");
        budgets.NewCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is BudgetEditorDialog, what: "budget dialog");
        var bd = (BudgetEditorDialog)h.Vm.Dialog!;
        bd.SuggestFromHistoryCommand.Execute(null);
        Assert.Contains(bd.Lines, l => l.Category.Name == "Groceries");
        Assert.Contains(bd.Lines, l => l.Category.Name == "Dining out");
        bd.Lines.First(l => l.Category.Name == "Dining out").Limit = "80";
        h.Screenshot("31-budget-editor");
        bd.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "budget saved");
        UiHarness.WaitUntil(() => !budgets.IsEmpty && budgets.Lines.Count >= 2, what: "budget lines");
        var dining = budgets.Lines.Single(l => l.Name == "Dining out");
        Assert.Equal(65m, dining.Spent);
        Assert.True(dining.IsWarning || dining.IsOver);
        h.Screenshot("32-budgets");

        // ---- Schedules & safe to spend ----
        var cf = Open<CashFlowViewModel>(shell, "cashflow");
        void AddSchedule(string name, ScheduleKind kind, string amount, DateTime first, bool essential = false, string? to = null)
        {
            cf.AddScheduleCommand.Execute(null);
            UiHarness.WaitUntil(() => h.Vm.Dialog is ScheduleEditorDialog, what: "schedule dialog");
            var sd = (ScheduleEditorDialog)h.Vm.Dialog!;
            sd.Name = name;
            sd.Kind = kind;
            sd.AmountText = amount;
            sd.FirstDate = first;
            sd.IsEssential = essential;
            sd.Account = sd.Accounts.First(a => a.Name == "Checking");
            if (to is not null) sd.ToAccount = sd.Accounts.First(a => a.Name == to);
            if (name == "Rent") h.Screenshot("33-schedule-editor");
            sd.SaveCommand.Execute(null);
            UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: $"{name} saved");
        }
        AddSchedule("Paycheck", ScheduleKind.Income, "2400", DateTime.Today.AddDays(12));
        AddSchedule("Rent", ScheduleKind.Bill, "1500", DateTime.Today.AddDays(3), essential: true);
        AddSchedule("Card payment", ScheduleKind.DebtPayment, "245", DateTime.Today.AddDays(6), to: "Card");
        cf = Open<CashFlowViewModel>(shell, "cashflow");
        UiHarness.WaitUntil(() => cf.Upcoming.Count >= 3 && cf.SafeLines.Count > 0, what: "upcoming + safe-to-spend");
        // Cash 3000 − 420 (groceries) = 2580; rent 1500 and card 245 due before payday; buffer 100.
        Assert.Equal(2580m, cf.CashAvailable);
        Assert.Equal(cf.SafeLines.Sum(l => l.Amount), cf.SafeCashBased);
        Assert.Equal(-1500m, cf.SafeLines.Single(l => l.Label == "Essential bills").Amount);
        Assert.Equal(-245m, cf.SafeLines.Single(l => l.Label == "Debt payments").Amount);
        cf.ToggleBreakdownCommand.Execute(null);
        h.Screenshot("34-cashflow");

        // Record the rent from the schedule → occurrence marked paid, one real transaction.
        var rent = cf.Upcoming.First(o => o.Name == "Rent");
        cf.RecordPaymentCommand.Execute(rent);
        UiHarness.WaitUntil(() => h.Vm.Dialog is RecordOccurrenceDialog, what: "record dialog");
        ((RecordOccurrenceDialog)h.Vm.Dialog!).SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "recorded");
        cf = Open<CashFlowViewModel>(shell, "cashflow");
        UiHarness.WaitUntil(() => cf.Upcoming.Any(o => o.Name == "Rent" && o.IsDone), what: "rent paid");
        Assert.Equal(1080m, cf.CashAvailable);
        Assert.Equal(0m, cf.SafeLines.Single(l => l.Label == "Essential bills").Amount);   // not counted again

        // What-if: move the card payment two weeks later.
        cf.WhatIfSchedule = cf.Schedules.First(s => s.Name == "Card payment");
        cf.WhatIfShiftDays = "14";
        cf.RunWhatIfCommand.Execute(null);
        UiHarness.WaitUntil(() => cf.WhatIfResult is not null, what: "what-if");
        Assert.Equal(2, cf.ForecastSeries.Count);
        h.Screenshot("35-what-if");

        // ---- Goal with formula ----
        var goals = Open<GoalsViewModel>(shell, "goals");
        goals.NewCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is GoalEditorDialog, what: "goal dialog");
        var gd = (GoalEditorDialog)h.Vm.Dialog!;
        Assert.True(gd.UseFormula);                       // emergency-fund template uses a formula
        gd.Formula = "months * monthly_essential_spending + bogus";
        Assert.False(gd.FormulaOk);
        Assert.Contains("bogus", gd.FormulaStatus);
        gd.Formula = "months * 1000";
        Assert.True(gd.FormulaOk);
        Assert.Contains("$6,000.00", gd.Preview);
        gd.Planned = "250";
        gd.Starting = "500";
        h.Screenshot("36-goal-editor");
        gd.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "goal saved");
        goals = Open<GoalsViewModel>(shell, "goals");
        UiHarness.WaitUntil(() => goals.Goals.Count == 1, what: "goal card");
        Assert.Equal("$6,000.00", goals.Goals[0].TargetText);
        Assert.Equal(500m, goals.Goals[0].Current);
        h.Screenshot("37-goals");

        // ---- Dashboard customization ----
        var dash = LedgerWorkflowTests.OpenDashboard(shell);
        UiHarness.WaitUntil(() => dash.Visible.Count > 5, what: "widgets");
        h.Screenshot("38-dashboard-full");
        dash.ToggleCustomizeCommand.Execute(null);
        var recent = dash.Widgets.OfType<RecentWidget>().Single();
        dash.HideCommand.Execute(recent);
        UiHarness.WaitUntil(() => dash.HiddenKinds.Contains(WidgetKind.Recent), what: "hidden");
        var spend = dash.Widgets.OfType<SpendingWidget>().Single();
        dash.ToggleChartCommand.Execute(spend);
        Assert.True(spend.IsBars);
        h.Screenshot("39-dashboard-customize");
        dash.ToggleCustomizeCommand.Execute(null);

        // Layout persists across navigation.
        dash = LedgerWorkflowTests.OpenDashboard(shell);
        Assert.False(dash.Widgets.OfType<RecentWidget>().Single().Config.Visible);
        Assert.True(dash.Widgets.OfType<SpendingWidget>().Single().IsBars);
    }
}
