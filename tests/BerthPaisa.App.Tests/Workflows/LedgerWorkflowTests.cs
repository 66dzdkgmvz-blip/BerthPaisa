// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Accounts;
using BerthPaisa.App.ViewModels.Dashboard;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.App.Tests.Workflows;

public class LedgerWorkflowTests
{
    internal static void AddAccount(UiHarness h, ShellViewModel shell, string name, AccountType type, string opening, string? limit = null)
    {
        shell.Navigate("accounts");
        UiHarness.WaitUntil(() => shell.CurrentPage is AccountsViewModel { IsLoading: false }, what: "accounts page");
        var page = (AccountsViewModel)shell.CurrentPage!;
        page.AddCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is AccountEditorDialog, what: "account dialog");
        var dlg = (AccountEditorDialog)h.Vm.Dialog!;
        dlg.Name = name;
        dlg.Type = dlg.Types.First(t => t.Type == type);
        dlg.OpeningBalance = opening;
        if (limit is not null) dlg.CreditLimit = limit;
        if (name == "Rewards Card") h.Screenshot("20-account-dialog");
        dlg.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null, what: "account saved");
    }

    internal static TransactionsViewModel OpenTransactions(ShellViewModel shell, TransactionsNavigation? nav = null)
    {
        shell.Navigate("transactions", nav);
        UiHarness.WaitUntil(() => shell.CurrentPage is TransactionsViewModel { IsLoading: false }, what: "transactions page");
        return (TransactionsViewModel)shell.CurrentPage!;
    }

    internal static TransactionEditorViewModel NewTx(TransactionsViewModel page)
    {
        page.NewCommand.Execute(null);
        UiHarness.WaitUntil(() => page.Editor is { IsNew: true }, what: "editor");
        return page.Editor!;
    }

    [AvaloniaFact]
    public void Record_transactions_split_with_friend_and_settle_reimbursement()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        OpenDashboard(shell);
        h.Screenshot("19-dashboard-empty");

        AddAccount(h, shell, "Everyday Checking", AccountType.Checking, "2500.00");
        AddAccount(h, shell, "Rewards Card", AccountType.CreditCard, "0", "6000");
        var accounts = (AccountsViewModel)shell.CurrentPage!;
        UiHarness.WaitUntil(() => accounts.Groups.Count == 2 && !accounts.IsLoading, what: "account groups");
        Assert.Equal(2500m, accounts.NetWorthValue);
        h.Screenshot("21-accounts");

        var tx = OpenTransactions(shell);
        var checking = tx.AccountFilters.First(a => a.Name == "Everyday Checking");
        var card = tx.AccountFilters.First(a => a.Name == "Rewards Card");

        // Paycheck
        var ed = NewTx(tx);
        ed.SetModeCommand.Execute("income");
        ed.AmountText = "3200";
        ed.Account = ed.Accounts.First(a => a.Id == checking.Id);
        ed.Payee = "Acme Corp payroll";
        ed.Category = ed.Categories.First(c => c.Name == "Salary & wages");
        ed.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.Editor is null && tx.TotalCount == 1, what: "paycheck saved");

        // Dinner on the card, $90 of which $50 is Priya's
        ed = NewTx(tx);
        ed.AmountText = "90.00";
        ed.Account = ed.Accounts.First(a => a.Id == card.Id);
        ed.Payee = "Nopa";
        ed.Category = ed.Categories.First(c => c.Name == "Dining out");
        ed.SplitWithSomeoneCommand.Execute(null);
        Assert.Equal(2, ed.Lines.Count);
        ed.Lines[0].AmountText = "40.00";
        ed.Lines[1].AmountText = "50.00";
        ed.Lines[1].Person = "Priya";
        Assert.Equal("Lines add up to the total.", ed.Remaining);
        h.Screenshot("22-editor-shared");
        ed.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.Editor is null && tx.TotalCount == 2, what: "dinner saved");

        // Pay the card from checking
        ed = NewTx(tx);
        ed.SetModeCommand.Execute("transfer");
        ed.AmountText = "90";
        ed.Account = ed.Accounts.First(a => a.Id == checking.Id);
        ed.TransferAccount = ed.Accounts.First(a => a.Id == card.Id);
        ed.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.Editor is null && tx.TotalCount == 4, what: "transfer saved (two legs)");
        h.Screenshot("23-transactions");

        // Dashboard reflects real records with no double counting.
        var dash = OpenDashboard(shell);
        Assert.Equal(3200m, W<MonthFlowWidget>(dash).Income);
        Assert.Equal(40m, W<MonthFlowWidget>(dash).Spending);        // only my share; the card payment is not spending
        Assert.Equal(50m, W<OwedWidget>(dash).Total);
        Assert.Equal(2500m + 3200m - 90m, W<NetWorthWidget>(dash).NetWorth);
        h.Screenshot("24-dashboard");

        // Priya pays back
        tx = OpenTransactions(shell, new TransactionsNavigation { SharedTab = true });
        UiHarness.WaitUntil(() => tx.Shared.People.Count == 1, what: "shared list");
        h.Screenshot("25-shared");
        var person = tx.Shared.People[0];
        Assert.Equal(50m, person.Outstanding);
        tx.Shared.RecordCommand.Execute(person);
        UiHarness.WaitUntil(() => h.Vm.Dialog is RecordReimbursementDialog, what: "reimbursement dialog");
        ((RecordReimbursementDialog)h.Vm.Dialog!).SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null && tx.Shared.TotalOutstanding == 0, what: "settled");

        dash = OpenDashboard(shell);
        Assert.Equal(3200m, W<MonthFlowWidget>(dash).Income);    // reimbursement is not income
        Assert.Equal(0m, W<OwedWidget>(dash).Total);
    }

    internal static T W<T>(DashboardViewModel d) where T : WidgetVm => d.Widgets.OfType<T>().Single();

    internal static DashboardViewModel OpenDashboard(ShellViewModel shell)
    {
        shell.Navigate("dashboard");
        UiHarness.WaitUntil(() => shell.CurrentPage is DashboardViewModel { IsLoading: false } d && d.Widgets.Count > 0, what: "dashboard");
        return (DashboardViewModel)shell.CurrentPage!;
    }

    [AvaloniaFact]
    public void Delete_and_undo_from_editor()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        AddAccount(h, shell, "Cash", AccountType.Cash, "100");
        var tx = OpenTransactions(shell);
        var ed = NewTx(tx);
        ed.AmountText = "12.5";
        ed.Payee = "Coffee";
        ed.SaveCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.TotalCount == 1, what: "saved");

        tx.Selected = tx.Rows[0];
        UiHarness.WaitUntil(() => tx.Editor is { IsNew: false }, what: "existing editor");
        tx.Editor!.DeleteCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.TotalCount == 0, what: "deleted");
        Assert.Equal("Undo", h.Vm.ToastActionLabel);
        h.Vm.ToastActionCommand.Execute(null);
        UiHarness.WaitUntil(() => tx.TotalCount == 1, what: "undone");
    }
}
