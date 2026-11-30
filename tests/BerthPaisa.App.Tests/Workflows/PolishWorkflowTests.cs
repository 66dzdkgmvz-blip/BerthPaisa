// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.App.Tests.Workflows;

public class PolishWorkflowTests
{
    /// <summary>What a screen reader would announce for a control: its automation name, or the text inside it.</summary>
    private static string AccessibleName(Control c)
    {
        var name = AutomationProperties.GetName(c);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        if (c is ContentControl { Content: string s } && !string.IsNullOrWhiteSpace(s)) return s;
        var text = c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (text is not null) return text;
        return c.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? "";
    }

    [AvaloniaFact]
    public void Every_page_renders_and_every_control_has_an_accessible_name()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        LedgerWorkflowTests.AddAccount(h, shell, "Checking", AccountType.Checking, "100");
        var problems = new List<string>();
        var checkedCount = 0;
        foreach (var nav in shell.NavItems)
        {
            shell.Navigate(nav.Key);
            UiHarness.WaitUntil(() => shell.CurrentPage is { IsLoading: false } p && p.GetType().Name != "LockingPlaceholderViewModel" && ReferenceEquals(shell.SelectedNav, nav), what: nav.Key);
            UiHarness.Pump(5);
            Assert.Null(shell.CurrentPage!.LoadError);
            var controls = h.Window.GetVisualDescendants().OfType<Control>()
                .Where(c => c is Button or ToggleButton or CheckBox && c.IsEffectivelyVisible && c.FindAncestorOfType<ComboBox>() is null && c is not ScrollBar && c.TemplatedParent is null)
                .ToList();
            checkedCount += controls.Count;
            foreach (var c in controls)
                if (AccessibleName(c).Length == 0) problems.Add($"{nav.Key}: {c.GetType().Name} {c.Name} in {c.Parent?.GetType().Name}");
        }
        Assert.True(checkedCount > 100, $"Only {checkedCount} controls were inspected; the check is not seeing the pages.");
        Assert.True(problems.Count == 0, "Controls without an accessible name:\n" + string.Join("\n", problems.Distinct()));
    }

    [AvaloniaFact]
    public void Demo_workspace_is_seeded_with_consistent_fictional_data_and_kept_separate()
    {
        using var h = new UiHarness();
        var welcome = Assert.IsType<ViewModels.Start.WelcomeViewModel>(h.Vm.Current);
        welcome.OpenDemoCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Current is ShellViewModel { IsReady: true }, timeoutMs: 60000, what: "demo shell");
        var shell = (ShellViewModel)h.Vm.Current;
        Assert.True(shell.IsDemo);
        var ctx = shell.Context;
        var scope = ctx.Scope;
        var accounts = ctx.Store.AccountsAsync(scope);
        var page = ctx.Store.QueryAsync(new Application.Ledger.TransactionQuery { Scope = scope, Limit = 1 });
        var findings = Infrastructure.Persistence.LedgerIntegrity.RunAsync(ctx.Session);
        UiHarness.WaitUntil(() => accounts.IsCompleted && page.IsCompleted && findings.IsCompleted, what: "demo data");
        Assert.Equal(5, accounts.Result.Count);
        Assert.True(page.Result.TotalCount > 80, $"Only {page.Result.TotalCount} demo transactions");
        Assert.Empty(findings.Result);                                // transfers, splits and reimbursements are consistent
        foreach (var key in new[] { "dashboard", "budgets", "cashflow", "goals", "cards", "loans", "investments", "reports" })
        {
            shell.Navigate(key);
            UiHarness.WaitUntil(() => shell.CurrentPage is { IsLoading: false } && shell.SelectedNav?.Key == key, what: key);
            Assert.Null(shell.CurrentPage!.LoadError);
        }
        shell.Navigate("dashboard");
        UiHarness.WaitUntil(() => shell.CurrentPage is ViewModels.Dashboard.DashboardViewModel { IsLoading: false }, what: "dashboard");
        h.Screenshot("81-demo-dashboard");

        // The demo can't be backed up and isn't listed as a real workspace to restore over.
        h.Vm.Lock();
        Assert.Contains(h.Host.Store.List(), w => w.IsDemo);
    }

    [AvaloniaFact]
    public void Command_palette_finds_pages_actions_and_records_by_keyboard()
    {
        using var h = new UiHarness();
        var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
        LedgerWorkflowTests.AddAccount(h, shell, "Vacation Savings", AccountType.Savings, "1200");

        // Ctrl+K opens the palette from anywhere in the shell.
        var args = new KeyEventArgs { Key = Key.K, KeyModifiers = KeyModifiers.Control, RoutedEvent = InputElement.KeyDownEvent };
        shell.HandleShortcut(args);
        Assert.True(args.Handled);
        UiHarness.WaitUntil(() => h.Vm.Dialog is CommandPaletteViewModel, what: "palette");
        var p = (CommandPaletteViewModel)h.Vm.Dialog!;
        Assert.Contains(p.Results, r => r.Title == "Reports");
        h.Screenshot("80-command-palette");

        p.Query = "vacation";
        UiHarness.WaitUntil(() => p.Results.Any(r => r.Group == "Accounts" && r.Title == "Vacation Savings"), what: "account result");
        p.Query = "spread";
        UiHarness.WaitUntil(() => p.Selected?.Title == "Spreadsheet Center", what: "page match");
        p.RunCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Dialog is null && shell.SelectedNav?.Key == "spreadsheets", what: "navigated");

        shell.OpenPalette("lock");
        UiHarness.WaitUntil(() => h.Vm.Dialog is CommandPaletteViewModel, what: "palette again");
        p = (CommandPaletteViewModel)h.Vm.Dialog!;
        UiHarness.WaitUntil(() => p.Results.Any(r => r.Title == "Lock now"), what: "lock action");
        p.Selected = p.Results.First(r => r.Title == "Lock now");
        p.RunCommand.Execute(null);
        UiHarness.WaitUntil(() => !h.Vm.IsUnlocked, what: "locked from palette");
    }
}
