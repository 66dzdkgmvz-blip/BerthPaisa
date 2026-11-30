// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Accounts;
using BerthPaisa.App.ViewModels.Investments;
using BerthPaisa.App.ViewModels.Scenarios;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Scenarios;

namespace BerthPaisa.App.Tests.Workflows;

public class InvestScenarioWorkflowTests
{
    private static T Open<T>(ShellViewModel shell, string key) where T : PageViewModel
    {
        shell.Navigate(key);
        UiHarness.WaitUntil(() => shell.CurrentPage is T { IsLoading: false }, what: key);
        return (T)shell.CurrentPage!;
    }

    /// <summary>Waits for a task while pumping the UI dispatcher; blocking on it would deadlock the headless UI thread.</summary>
    private static T Await<T>(Task<T> task)
    {
        UiHarness.WaitUntil(() => task.IsCompleted, what: "background task");
        return task.GetAwaiter().GetResult();
    }

    [AvaloniaFact]
    public void Holdings_prices_valuation_and_scenarios_with_approved_goal_changes()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        LedgerWorkflowTests.AddAccount(h, shell, "Checking", AccountType.Checking, "4000");
        LedgerWorkflowTests.AddAccount(h, shell, "Brokerage", AccountType.Investment, "10000");

        // ---- Security & purchase ----
        var inv = Open<InvestmentsViewModel>(shell, "investments");
        Assert.False(inv.IsEmpty);
        inv.AddSecurityCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is SecurityDialog, what: "security dialog");
        var sd = (SecurityDialog)h.Vm.Dialog!;
        sd.Symbol = "vti&x";
        sd.SaveCommand.Execute(null);
        Assert.NotNull(sd.Error);                                  // only plain tickers are accepted
        sd.Symbol = "vti";
        sd.Name = "Total Stock Market ETF";
        sd.AssetClass = AssetClass.Etf;
        sd.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "security saved");

        inv.AddTransactionCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is InvestmentTxnDialog, what: "txn dialog");
        var td = (InvestmentTxnDialog)h.Vm.Dialog!;
        Assert.Equal("VTI", td.Security.Security!.Symbol);
        td.Type = InvestmentTxnType.Buy;
        td.Quantity = "10";
        td.Price = "200";
        td.Fees = "0";
        h.Screenshot("50-investment-dialog");
        td.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "buy saved");
        inv = Open<InvestmentsViewModel>(shell, "investments");
        UiHarness.WaitUntil(() => inv.Holdings.Count == 1, what: "holding");
        Assert.False(inv.Holdings[0].HasPrice);                    // valued at cost until a price exists
        Assert.Equal(10000m, inv.TotalValue);                      // 8000 cash + 2000 at cost

        // Overselling is refused in the dialog.
        inv.AddTransactionCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is InvestmentTxnDialog, what: "sell dialog");
        td = (InvestmentTxnDialog)h.Vm.Dialog!;
        td.Type = InvestmentTxnType.Sell;
        td.Quantity = "20";
        td.Price = "210";
        td.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => td.Error is not null, what: "oversell error");
        Assert.Contains("more shares", td.Error);
        td.CancelCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "sell cancelled");

        // ---- Prices: opt-in downloads send only the ticker; manual prices win ----
        inv.ShowTabCommand.Execute("prices");
        inv.RefreshPricesCommand.Execute(null);
        UiHarness.WaitUntil(() => inv.PriceStatus is not null, what: "price status");
        Assert.Contains("turned off", inv.PriceStatus);
        Assert.Empty(h.MarketPrices.Requested);
        inv.ToggleMarketPricesCommand.Execute(null);
        UiHarness.WaitUntil(() => inv.PriceStatus?.StartsWith("Updated") == true, what: "prices refreshed");
        Assert.Equal(["VTI"], h.MarketPrices.Requested);
        inv = Open<InvestmentsViewModel>(shell, "investments");
        UiHarness.WaitUntil(() => inv.Holdings.Count == 1 && inv.Holdings[0].HasPrice, what: "priced holding");
        Assert.Equal(2500m, inv.Holdings[0].Value);
        Assert.Equal(10500m, inv.TotalValue);

        inv.SetHoldingPriceCommand.Execute(inv.Holdings[0]);
        UiHarness.WaitUntil(() => h.Vm.Dialog is PriceDialog, what: "price dialog");
        var pd = (PriceDialog)h.Vm.Dialog!;
        pd.PriceText = "260";
        pd.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "price saved");
        inv = Open<InvestmentsViewModel>(shell, "investments");
        UiHarness.WaitUntil(() => inv.Holdings.Count == 1 && inv.Holdings[0].Value == 2600m, what: "manual price used");
        Assert.Equal(600m, inv.TotalGain);
        h.Screenshot("51-investments-holdings");
        inv.ShowTabCommand.Execute("allocation");
        Assert.Equal(2, inv.Allocation.Count);                     // ETF + cash
        h.Screenshot("52-investments-allocation");

        // ---- Accounts page values the brokerage at cash + holdings ----
        var accounts = Open<AccountsViewModel>(shell, "accounts");
        var brokerage = accounts.Groups.SelectMany(g => g.Accounts).Single(a => a.Name == "Brokerage");
        Assert.Equal(10600m, brokerage.DisplayBalance);
        Assert.Equal(14600m, accounts.NetWorthValue);

        // ---- Scenarios ----
        var ctx = shell.Context;
        var goal = Await(ctx.Planning.SaveGoalAsync(new Goal(Guid.CreateVersion7(), ctx.PrimaryProfile.Id, "Vacation", GoalKind.Travel, 3000m, null, 0, null, 1, 100m, null, 0, 0, [], []),
            ctx.CashFlowOptions));

        var sc = Open<ScenariosViewModel>(shell, "scenarios");
        Assert.True(sc.IsEmpty);
        sc.NewCommand.Execute(null);
        UiHarness.WaitUntil(() => sc.Selected is not null && sc.Variants.Count == 3 && sc.GoalRows.Count == 1, what: "scenario created");
        Assert.Equal(10600m, sc.Selected!.S.Start.Investments);     // captured at value, not ledger cash
        Assert.Equal(4000m, sc.Selected.S.Start.Cash);

        sc.AddEventCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is LifeEventDialog, what: "event dialog");
        var ed = (LifeEventDialog)h.Vm.Dialog!;
        ed.Kind = LifeEventKind.OneTimeExpense;
        ed.EventName = "New roof";
        ed.Amount = "-5";
        ed.SaveCommand.Execute(null);
        Assert.NotNull(ed.Error);
        ed.Amount = "5000";
        ed.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null && sc.Events.Count == 1, what: "event saved");

        sc.Years = "5";
        sc.InvestmentReturn = "abc";
        sc.SaveAndRunCommand.Execute(null);
        UiHarness.WaitUntil(() => sc.EditorError is not null, what: "editor error");
        sc.InvestmentReturn = "5";
        sc.SaveAndRunCommand.Execute(null);
        UiHarness.WaitUntil(() => sc.Selected?.S.Assumptions.Years == 5 && sc.Variants.Count == 3, what: "saved & run");
        var expected = sc.Variants.Single(v => v.Variant == "Expected").EndNetWorth;
        Assert.True(sc.Variants.Single(v => v.Variant == "Conservative").EndNetWorth < expected);
        Assert.True(sc.Variants.Single(v => v.Variant == "Optimistic").EndNetWorth > expected);

        sc.RunLabel = "Baseline";
        sc.SaveRunCommand.Execute(null);
        UiHarness.WaitUntil(() => sc.Runs.Count == 1, what: "run saved");
        sc.VerifyRunCommand.Execute(sc.Runs[0]);
        Assert.Contains("reproduced exactly", sc.RunStatus);
        h.Screenshot("53-scenario");

        // Goal changes: nothing changes until the preview is approved.
        sc.GoalRows[0].PlannedText = "250";
        sc.ApplyToGoalsCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is ApplyScenarioDialog, what: "apply preview");
        var ad = (ApplyScenarioDialog)h.Vm.Dialog!;
        Assert.Single(ad.Lines);
        Assert.Equal("$250.00", ad.Lines[0].Proposed);
        h.Screenshot("54-scenario-apply-preview");
        ad.CancelCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "apply cancelled");
        Assert.Equal(100m, Await(ctx.PlanningStore.GoalsAsync(ctx.Scope)).Single().PlannedMonthly);

        sc.ApplyToGoalsCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is ApplyScenarioDialog, what: "apply preview again");
        ((ApplyScenarioDialog)h.Vm.Dialog!).ApplyCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "applied");
        UiHarness.WaitUntil(() => Await(ctx.PlanningStore.GoalsAsync(ctx.Scope)).Single().PlannedMonthly == 250m, what: "goal updated");
        Assert.Equal(goal.Id, Await(ctx.PlanningStore.GoalsAsync(ctx.Scope)).Single().Id);
    }
}
