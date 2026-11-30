// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Debt;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.App.Tests.Workflows;

public class DebtWorkflowTests
{
    private static T Open<T>(ShellViewModel shell, string key) where T : PageViewModel
    {
        shell.Navigate(key);
        UiHarness.WaitUntil(() => shell.CurrentPage is T { IsLoading: false }, what: key);
        return (T)shell.CurrentPage!;
    }

    [AvaloniaFact]
    public void Cards_loans_calculators_payoff_plan_and_benchmarks()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        LedgerWorkflowTests.AddAccount(h, shell, "Checking", AccountType.Checking, "4000");
        LedgerWorkflowTests.AddAccount(h, shell, "Sapphire Card", AccountType.CreditCard, "1800", "8000");   // owes 1,800
        LedgerWorkflowTests.AddAccount(h, shell, "Car loan", AccountType.AutoLoan, "18000");                 // owes 18,000

        // ---- Card terms ----
        var cards = Open<CreditCardsViewModel>(shell, "cards");
        UiHarness.WaitUntil(() => cards.Selected is not null, what: "card selected");
        Assert.Equal(1800m, cards.TotalOwed);
        Assert.Equal(0.225m, cards.OverallUtilization);
        cards.EditTermsCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is CardTermsDialog, what: "terms dialog");
        var td = (CardTermsDialog)h.Vm.Dialog!;
        td.Issuer = "Example Bank";
        td.Network = "Visa";
        td.PurchaseApr = "24.99";
        td.DueDay = "21";
        td.StatementBalance = "1500";
        td.RewardKind = Domain.Debt.RewardKind.Points;
        td.BaseRate = "1";
        td.PointValue = "1.25";
        td.Rules = "Dining=3";
        td.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "terms saved");
        cards = Open<CreditCardsViewModel>(shell, "cards");
        UiHarness.WaitUntil(() => cards.Selected?.O.Terms is not null && cards.PayoffOptions.Count > 0, what: "card detail");
        Assert.Equal(1500m, cards.Selected!.O.PayToAvoidInterest);
        Assert.Contains(cards.PayoffOptions, p => p.Label == "Minimum payment only");
        h.Screenshot("40-credit-cards");

        // ---- Loan terms & payment ----
        var loans = Open<LoansViewModel>(shell, "loans");
        UiHarness.WaitUntil(() => loans.Selected is not null, what: "loan selected");
        loans.EditTermsCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is LoanTermsDialog, what: "loan dialog");
        var ld = (LoanTermsDialog)h.Vm.Dialog!;
        ld.Lender = "Credit Union";
        ld.Principal = "22000";
        ld.Apr = "6";
        ld.Term = "60";
        ld.ComputePaymentCommand.Execute(null);
        Assert.Equal("425.32", ld.Payment);
        ld.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "loan saved");
        loans = Open<LoansViewModel>(shell, "loans");
        UiHarness.WaitUntil(() => loans.Schedule.Count > 0, what: "schedule");
        Assert.Equal(0m, loans.Schedule[^1].Balance);
        Assert.Equal(90.00m, loans.Schedule[0].Interest);       // 18000 × 0.5%

        loans.ExtraMonthly = "100";
        loans.SimulateExtraCommand.Execute(null);
        Assert.Contains("Interest saved", loans.ExtraResult);
        loans.RefiApr = "4.5";
        loans.RefiFees = "400";
        loans.CompareRefinanceCommand.Execute(null);
        Assert.Contains("New payment", loans.RefiResult);
        h.Screenshot("41-loans");

        loans.RecordPaymentCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is LoanPaymentDialog, what: "payment dialog");
        var pd = (LoanPaymentDialog)h.Vm.Dialog!;
        Assert.Equal("90.00", pd.InterestText);
        pd.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "payment recorded");
        loans = Open<LoansViewModel>(shell, "loans");
        UiHarness.WaitUntil(() => loans.Selected is not null, what: "loan reloaded");
        Assert.Equal(18000m - (425.32m - 90m), loans.Selected!.Owed);

        // ---- Calculators ----
        loans.ShowTabCommand.Execute("calc");
        loans.CalcPrincipal = "20000";
        loans.CalcApr = "6";
        loans.CalcTerm = "60";
        loans.CalculateCommand.Execute(null);
        Assert.StartsWith("$386.66/month", loans.CalcResult);
        Assert.Contains(loans.TermOptions, t => t.Months == 72);
        loans.AffIncome = "8000";
        loans.AffDebts = "500";
        loans.AffApr = "6.5";
        loans.CalculateAffordabilityCommand.Execute(null);
        Assert.Contains("Up to about", loans.AffHeadline);
        loans.CalculateOwnershipCommand.Execute(null);
        Assert.Contains("Over 60 months", loans.TcoResult);
        h.Screenshot("42-loan-calculators");

        // ---- Payoff plan ----
        loans.ShowTabCommand.Execute("plan");
        loans.PlanBudget = "1200";
        loans.PlanPayoffCommand.Execute(null);
        UiHarness.WaitUntil(() => loans.PlanRows.Count == 2, what: "plan");
        Assert.Contains("Debt-free in about", loans.PlanSummary);
        Assert.Equal("Sapphire Card", loans.PlanRows[0].Name);   // avalanche: highest APR first
        h.Screenshot("43-payoff-plan");

        // ---- Benchmarks (fake offline provider) ----
        loans.ShowTabCommand.Execute("rates");
        loans.RefreshBenchmarksCommand.Execute(null);
        UiHarness.WaitUntil(() => loans.RefreshStatus is not null, what: "refresh status");
        Assert.Contains("turned off", loans.RefreshStatus);
        Assert.Empty(h.PublicProvider.Requested);                 // nothing requested while disabled
        loans.TogglePublicDataCommand.Execute(null);
        UiHarness.WaitUntil(() => loans.RefreshStatus?.StartsWith("Updated") == true, what: "refreshed");
        Assert.All(h.PublicProvider.Requested, code => Assert.Matches("^[A-Z0-9_]+$", code));
        var m30 = loans.Benchmarks.Single(b => b.View.Definition.Code == "MORTGAGE30US");
        Assert.Equal("6.25%", m30.Published);
        m30.OverrideText = "5.875";
        m30.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => loans.Benchmarks.Single(b => b.View.Definition.Code == "MORTGAGE30US").View.UsingOverride, what: "override");
        loans.RefreshBenchmarksCommand.Execute(null);
        UiHarness.WaitUntil(() => loans.RefreshStatus?.StartsWith("Updated") == true, what: "refreshed again");
        Assert.Equal(5.875m, loans.Benchmarks.Single(b => b.View.Definition.Code == "MORTGAGE30US").View.Effective);   // override survives refresh
        h.Screenshot("44-benchmarks");
    }
}
