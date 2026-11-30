// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Shell;

public sealed record PaletteItem(string Group, string Title, string Subtitle, string Icon, Func<Task> Run);

/// <summary>
/// Command palette and global search (Ctrl+K). Matches pages and actions by name, and searches accounts, transactions,
/// documents, goals and scenarios in the current profile scope. Everything runs locally against the encrypted workspace.
/// </summary>
public sealed partial class CommandPaletteViewModel : DialogViewModel
{
    private readonly ShellViewModel _shell;
    private CancellationTokenSource? _cts;

    public CommandPaletteViewModel(ShellViewModel shell, string? initial = null)
    {
        _shell = shell;
        Query = initial ?? "";
        _ = SearchAsync(Query);
    }

    public override string Title => "Go to or search";
    public override double DialogWidth => 640;
    private WorkspaceContext Ctx => _shell.Context;

    [ObservableProperty] public partial string Query { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PaletteItem> Results { get; set; } = [];
    [ObservableProperty] public partial PaletteItem? Selected { get; set; }
    [ObservableProperty] public partial bool Searching { get; set; }

    partial void OnQueryChanged(string value) => _ = SearchAsync(value);

    private IEnumerable<PaletteItem> Commands()
    {
        foreach (var n in _shell.NavItems)
            yield return new PaletteItem("Go to", n.Title, n.Shortcut ?? "", n.Icon, Go(n.Key));
        yield return new PaletteItem("Actions", "New transaction", "Ctrl+N", "Icon.Plus", Go("transactions", new TransactionsNavigation { NewTransaction = true }));
        yield return new PaletteItem("Actions", "Import a bank or card file", "Spreadsheet Center", "Icon.Upload", Go("spreadsheets"));
        yield return new PaletteItem("Actions", "Back up this workspace", "Settings → Backup", "Icon.Archive", Go("settings", "backup"));
        yield return new PaletteItem("Actions", "Tax summary", "Reports", "Icon.Reports", Go("reports"));
        yield return new PaletteItem("Actions", "Store a document", "Documents", "Icon.Documents", Go("documents"));
        yield return new PaletteItem("Actions", "Check data integrity", "Settings → Recovery", "Icon.Shield", Go("settings", "recovery"));
        yield return new PaletteItem("Actions", "Lock now", "Ctrl+L", "Icon.Lock", () => { Close(false); Ctx.Main.Lock(); return Task.CompletedTask; });
    }

    private Func<Task> Go(string key, object? parameter = null) => () =>
    {
        Close(true);
        _shell.Navigate(key, parameter);
        return Task.CompletedTask;
    };

    private static bool Matches(string text, string q) => text.Contains(q, StringComparison.OrdinalIgnoreCase)
        || q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private async Task SearchAsync(string text)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var q = text.Trim();
        var results = Commands().Where(c => q.Length == 0 || Matches(c.Title, q) || Matches(c.Subtitle, q)).Take(q.Length == 0 ? 30 : 12).ToList();
        Results = results;
        Selected = results.FirstOrDefault();
        if (q.Length < 2) return;
        try
        {
            await Task.Delay(120, cts.Token);   // debounce typing
            Searching = true;
            var data = new List<PaletteItem>();
            var scope = Ctx.Scope;
            foreach (var a in (await Ctx.Store.AccountsAsync(scope)).Where(a => Matches(a.Name, q) || Matches(a.Institution ?? "", q)).Take(6))
                data.Add(new PaletteItem("Accounts", a.Name, a.Type.DisplayName() + (Ctx.IsOverview ? $" · {Ctx.ProfileName(a.ProfileId)}" : ""), "Icon.Accounts",
                    Go("transactions", new TransactionsNavigation { AccountId = a.Id })));
            var page = await Ctx.Store.QueryAsync(new TransactionQuery { Scope = scope, Text = q, Limit = 8 });
            foreach (var t in page.Rows)
                data.Add(new PaletteItem("Transactions", t.Payee ?? t.CategoryLabel, $"{Fmt.Date(t.Date)} · {MoneyMath.Format(t.Amount, showPlus: true)} · {t.AccountName}", "Icon.Transactions",
                    Go("transactions", new TransactionsNavigation { Text = t.Payee ?? q })));
            if (page.TotalCount > page.Rows.Count)
                data.Add(new PaletteItem("Transactions", $"All {page.TotalCount:N0} matching transactions", $"Search “{q}” in Transactions", "Icon.Search", Go("transactions", new TransactionsNavigation { Text = q })));
            foreach (var d in (await Ctx.Documents.Store.ListAsync(scope)).Where(d => Matches(d.FileName, q) || Matches(d.Note ?? "", q)).Take(5))
                data.Add(new PaletteItem("Documents", d.FileName, d.Note ?? d.LinkedTo ?? "", "Icon.Documents", Go("documents")));
            foreach (var g in (await Ctx.PlanningStore.GoalsAsync(scope)).Where(g => Matches(g.Name, q)).Take(5))
                data.Add(new PaletteItem("Goals", g.Name, "Goals & Planning", "Icon.Goals", Go("goals")));
            foreach (var s in (await Ctx.Scenarios.Store.ScenariosAsync(scope)).Where(s => Matches(s.Name, q)).Take(5))
                data.Add(new PaletteItem("Scenarios", s.Name, "Scenarios", "Icon.Planning", Go("scenarios")));
            if (cts.IsCancellationRequested) return;
            Results = [.. results, .. data];
            Selected ??= Results.FirstOrDefault();
        }
        catch (TaskCanceledException) { }
        catch (ObjectDisposedException) { }
        finally { if (ReferenceEquals(cts, _cts)) Searching = false; }
    }

    [RelayCommand]
    private async Task RunAsync(PaletteItem? item)
    {
        var target = item ?? Selected ?? Results.FirstOrDefault();
        if (target is not null) await target.Run();
    }

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        var i = Selected is null ? -1 : Results.ToList().IndexOf(Selected);
        Selected = Results[Math.Clamp(i + delta, 0, Results.Count - 1)];
    }

    [RelayCommand] private void Cancel() => Close(false);
}
