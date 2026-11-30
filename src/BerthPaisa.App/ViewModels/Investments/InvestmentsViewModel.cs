// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Investments;

using Security = BerthPaisa.Domain.Investments.Security;

public sealed record PortfolioRowVm(AccountPortfolio P, string ProfileName, bool ShowProfile)
{
    public string Name => P.Account.Name;
    public string Detail => string.Join(" · ", new[] { P.Account.Type.DisplayName(), P.Account.Institution, ShowProfile ? ProfileName : null }.Where(s => !string.IsNullOrEmpty(s)));
    public decimal Total => P.TotalValue;
    public decimal Cash => P.Cash;
    public decimal HoldingsValue => P.HoldingsValue;
    public string GainText => P.UnrealizedGain is decimal g ? $"{MoneyMath.Format(g, showPlus: true)} unrealized" : P.Holdings.Count == 0 ? "No holdings" : "Gain unknown (no prices)";
    public string MwrText => P.Mwr is decimal r ? $"Money-weighted {MoneyMath.FormatPercent(r, 1)}" : "Money-weighted —";
    public string TwrText => P.Twr is decimal r ? $"Time-weighted {MoneyMath.FormatPercent(r, 1)}" : "Time-weighted —";
    public string ReturnNotes => string.Join(" ", new[] { P.MwrNote, P.TwrNote }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
    public bool HasProblems => P.State.Problems.Count > 0;
    public string Problems => string.Join("\n", P.State.Problems);
    public bool HasUnpriced => P.HoldingsWithoutPrice > 0;
    public string UnpricedText => $"{P.HoldingsWithoutPrice} holding(s) have no price and are counted at cost.";
}

public sealed record HoldingRowVm(Holding H, string AccountName, Guid AccountId)
{
    public Security Security => H.Security;
    public string Symbol => H.Security.Symbol ?? "—";
    public string Name => H.Security.Name;
    public string Quantity => H.Quantity.ToString("#,0.####", CultureInfo.CurrentCulture);
    public decimal CostBasis => H.CostBasis;
    public string AverageCost => MoneyMath.Format(H.AverageCost);
    public string PriceText => H.Price is decimal p ? MoneyMath.Format(p) : "No price";
    public string PriceSource => H.PriceDate is DateOnly d ? $"{(H.PriceSource == "manual" ? "Entered" : H.PriceSource)} · {Fmt.Date(d)}" : "Counted at cost";
    public decimal Value => H.MarketValue ?? H.CostBasis;
    public bool HasPrice => H.Price is not null;
    public string GainText => H.UnrealizedGain is decimal g ? $"{MoneyMath.Format(g, showPlus: true)} ({MoneyMath.FormatPercent(H.UnrealizedPct ?? 0, 1)})" : "—";
    public bool IsLoss => H.UnrealizedGain < 0;
}

public sealed record InvestmentTxnRowVm(InvestmentTxn T, string AccountName, string SecurityLabel)
{
    public string Date => Fmt.Date(T.Date);
    public string Type => Fmt.Words(T.Type);
    public string Detail => T.Type switch
    {
        InvestmentTxnType.Buy or InvestmentTxnType.Sell => $"{T.Quantity:#,0.####} × {MoneyMath.Format(T.Price)}" + (T.Fees > 0 ? $" + {MoneyMath.Format(T.Fees)} fees" : ""),
        InvestmentTxnType.Split => $"{T.Quantity:0.####}-for-1",
        InvestmentTxnType.ShareTransferIn => $"{T.Quantity:#,0.####} shares, cost {MoneyMath.Format(T.Amount)}" + (T.AcquiredOn is DateOnly a ? $", acquired {Fmt.Date(a)}" : ""),
        InvestmentTxnType.ShareTransferOut => $"{T.Quantity:#,0.####} shares",
        _ => MoneyMath.Format(T.Amount),
    };
    public decimal CashEffect => T.Type switch
    {
        InvestmentTxnType.Buy => -MoneyMath.Round(T.Quantity * T.Price + T.Fees),
        InvestmentTxnType.Sell => MoneyMath.Round(T.Quantity * T.Price - T.Fees),
        InvestmentTxnType.Dividend or InvestmentTxnType.Interest or InvestmentTxnType.ExternalContribution => T.Amount,
        InvestmentTxnType.Fee or InvestmentTxnType.ExternalWithdrawal => -T.Amount,
        _ => 0,
    };
}

public sealed record WatchRowVm(Security Security, PricePoint? Latest, bool Held)
{
    public string Symbol => Security.Symbol ?? "—";
    public string Name => Security.Name;
    public string Class => Fmt.Words(Security.AssetClass);
    public string PriceText => Latest is null ? "No price" : MoneyMath.Format(Latest.Price);
    public string PriceSource => Latest is null ? "" : $"{(Latest.Source == "manual" ? "Entered" : Latest.Source)} · {Fmt.Date(Latest.Date)}";
}

public sealed record AllocationRowVm(string Label, decimal Value, decimal Share, string BrushKey)
{
    public string ShareText => MoneyMath.FormatPercent(Share, 1);
}

public sealed record RealizedRowVm(string Label, decimal ShortTerm, decimal LongTerm);

public sealed partial class InvestmentsViewModel : WorkspacePageViewModel
{
    public InvestmentsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Investments";

    [ObservableProperty] public partial string Tab { get; set; } = "holdings";
    [ObservableProperty] public partial IReadOnlyList<PortfolioRowVm> Portfolios { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<HoldingRowVm> Holdings { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<InvestmentTxnRowVm> Activity { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<WatchRowVm> Watchlist { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AllocationRowVm> Allocation { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DonutSlice> AllocationSlices { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<RealizedRowVm> Realized { get; set; } = [];
    [ObservableProperty] public partial decimal TotalValue { get; set; }
    [ObservableProperty] public partial decimal TotalCash { get; set; }
    [ObservableProperty] public partial decimal? TotalGain { get; set; }
    [ObservableProperty] public partial decimal Dividends { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    [ObservableProperty] public partial bool MarketPricesEnabled { get; set; }
    [ObservableProperty] public partial string? PriceStatus { get; set; }

    public string ProviderName => Ctx.Host.MarketPrices.DisplayName;

    protected override async Task LoadAsync()
    {
        MarketPricesEnabled = Ctx.Current.MarketPricesEnabled;
        var portfolios = await Ctx.Investments.PortfoliosAsync(Ctx.Scope);
        Portfolios = portfolios.Select(p => new PortfolioRowVm(p, Ctx.ProfileName(p.Account.ProfileId), Ctx.IsOverview)).ToList();
        IsEmpty = Portfolios.Count == 0;
        TotalValue = portfolios.Sum(p => p.TotalValue);
        TotalCash = portfolios.Sum(p => p.Cash);
        var gains = portfolios.Where(p => p.UnrealizedGain is not null).Select(p => p.UnrealizedGain!.Value).ToList();
        TotalGain = gains.Count == 0 ? null : gains.Sum();
        Dividends = portfolios.Sum(p => p.State.Dividends + p.State.Interest);

        Holdings = portfolios.SelectMany(p => p.Holdings.Select(h => new HoldingRowVm(h, p.Account.Name, p.Account.Id))).OrderByDescending(h => h.Value).ToList();

        var securities = (await Ctx.Investments.Store.SecuritiesAsync()).ToDictionary(s => s.Id);
        var accountNames = portfolios.ToDictionary(p => p.Account.Id, p => p.Account.Name);
        var txns = await Ctx.Investments.Store.TransactionsAsync(accountNames.Keys.ToList());
        Activity = txns.OrderByDescending(t => t.Date)
            .Select(t => new InvestmentTxnRowVm(t, accountNames.GetValueOrDefault(t.AccountId, ""), t.SecurityId is Guid sid && securities.TryGetValue(sid, out var s) ? s.Symbol ?? s.Name : ""))
            .ToList();

        var latest = await Ctx.Investments.Store.LatestPricesAsync();
        var watched = (await Ctx.Investments.Store.WatchlistAsync()).Select(w => w.Security.Id).ToHashSet();
        var held = Holdings.Select(h => h.Security.Id).ToHashSet();
        Watchlist = securities.Values.Where(s => watched.Contains(s.Id) || held.Contains(s.Id))
            .OrderBy(s => s.Symbol ?? s.Name)
            .Select(s => new WatchRowVm(s, latest.GetValueOrDefault(s.Id), held.Contains(s.Id))).ToList();

        // Allocation by asset class; uninvested cash is its own slice.
        var byClass = Holdings.GroupBy(h => h.Security.AssetClass).Select(g => (Label: Fmt.Words(g.Key), Value: g.Sum(h => h.Value))).ToList();
        if (TotalCash > 0) byClass.Add(("Cash in accounts", TotalCash));
        var total = byClass.Sum(x => Math.Max(0, x.Value));
        Allocation = byClass.Where(x => x.Value > 0).OrderByDescending(x => x.Value)
            .Select((x, i) => new AllocationRowVm(x.Label, x.Value, total == 0 ? 0 : x.Value / total, $"Bp.Chart.{Math.Min(i + 1, 8)}")).ToList();
        AllocationSlices = Allocation.Select(a => new DonutSlice(a.Label, a.Value, a.BrushKey)).ToList();

        var year = WorkspaceContext.Today.Year;
        var realized = portfolios.SelectMany(p => p.State.Realized).ToList();
        Realized =
        [
            new RealizedRowVm($"{year} so far", realized.Where(r => r.Sold.Year == year && !r.LongTerm).Sum(r => r.Gain), realized.Where(r => r.Sold.Year == year && r.LongTerm).Sum(r => r.Gain)),
            new RealizedRowVm("All years", realized.Where(r => !r.LongTerm).Sum(r => r.Gain), realized.Where(r => r.LongTerm).Sum(r => r.Gain)),
        ];
    }

    [RelayCommand] private void ShowTab(string tab) => Tab = tab;

    [RelayCommand] private void AddAccount() => Shell.Navigate("accounts");

    private async Task<IReadOnlyList<Account>> InvestmentAccountsAsync() =>
        (await Ctx.Store.AccountsAsync(Ctx.Scope)).Where(a => a.Type.IsInvestment()).ToList();

    [RelayCommand]
    private async Task AddTransactionAsync()
    {
        var accounts = await InvestmentAccountsAsync();
        if (accounts.Count == 0) { Ctx.Main.ShowToast("Add a brokerage or retirement account in Accounts first."); return; }
        var dlg = new InvestmentTxnDialog(Ctx, accounts, await Ctx.Investments.Store.SecuritiesAsync(), null);
        if (await Ctx.Main.ShowDialogAsync(dlg)) { Ctx.NotifyDataChanged(); Ctx.Main.ShowToast($"{Fmt.Words(dlg.Type)} recorded."); }
    }

    [RelayCommand]
    private async Task EditTransactionAsync(InvestmentTxnRowVm row)
    {
        var dlg = new InvestmentTxnDialog(Ctx, await InvestmentAccountsAsync(), await Ctx.Investments.Store.SecuritiesAsync(), row.T);
        if (await Ctx.Main.ShowDialogAsync(dlg)) Ctx.NotifyDataChanged();
    }

    [RelayCommand]
    private async Task DeleteTransactionAsync(InvestmentTxnRowVm row)
    {
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Delete this {row.Type.ToLowerInvariant()}?",
                "Holdings, cost basis and returns are recalculated without it.", "Delete", destructive: true)))
            return;
        await Ctx.Investments.Store.DeleteTransactionAsync(row.T.Id);
        Ctx.NotifyDataChanged();
    }

    [RelayCommand]
    private async Task AddSecurityAsync()
    {
        var dlg = new SecurityDialog(null, watch: true);
        if (!await Ctx.Main.ShowDialogAsync(dlg) || dlg.Result is null) return;
        await Ctx.Investments.Store.SaveSecurityAsync(dlg.Result, dlg.Watch);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task EditSecurityAsync(WatchRowVm row)
    {
        var dlg = new SecurityDialog(row.Security, watch: true);
        if (!await Ctx.Main.ShowDialogAsync(dlg) || dlg.Result is null) return;
        await Ctx.Investments.Store.SaveSecurityAsync(dlg.Result, dlg.Watch);
        Ctx.NotifyDataChanged();
    }

    [RelayCommand] private Task SetHoldingPriceAsync(HoldingRowVm row) => SetPriceAsync(row.Security, row.H.Price);
    [RelayCommand] private Task SetWatchPriceAsync(WatchRowVm row) => SetPriceAsync(row.Security, row.Latest?.Price);

    private async Task SetPriceAsync(Security s, decimal? current)
    {
        var dlg = new PriceDialog(s, current);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        await Ctx.Investments.SetManualPriceAsync(s.Id, dlg.SelectedDate, dlg.ParsedPrice, DateTimeOffset.UtcNow);
        Ctx.NotifyDataChanged();
    }

    [RelayCommand]
    private async Task RefreshPricesAsync()
    {
        if (!Ctx.Current.MarketPricesEnabled) { PriceStatus = "Quote downloads are turned off. Turn them on to refresh, or enter prices yourself."; return; }
        PriceStatus = "Refreshing…";
        var (updated, failed, errors) = await Ctx.Investments.RefreshPricesAsync(Ctx.Host.MarketPrices, () => DateTimeOffset.UtcNow, CancellationToken.None);
        Ctx.Host.Log.Info("prices.refresh", ("count", updated), ("rejected", failed));
        await RefreshAsync();
        Ctx.NotifyDataChanged();
        PriceStatus = updated == 0 && failed == 0 ? "No held or watched securities have a ticker to look up."
            : failed == 0 ? $"Updated {updated} price(s). Quotes are delayed end-of-day closes."
            : $"Updated {updated}; {failed} could not be refreshed. Earlier prices are kept. {errors.FirstOrDefault()}";
    }

    [RelayCommand]
    private async Task ToggleMarketPricesAsync()
    {
        var enable = !Ctx.Current.MarketPricesEnabled;
        await Ctx.UpdateSettingsAsync(s => s with { MarketPricesEnabled = enable });
        MarketPricesEnabled = enable;
        PriceStatus = enable ? "Turned on. Only ticker symbols (like VTI) are sent to the quote service; nothing about your holdings or accounts." : "Turned off. Stored prices remain.";
        if (enable) await RefreshPricesAsync();
    }
}

public sealed record SecurityOption(Security? Security, string Label);

public sealed partial class InvestmentTxnDialog : DialogViewModel
{
    private readonly WorkspaceContext _ctx;
    private readonly InvestmentTxn? _existing;

    public InvestmentTxnDialog(WorkspaceContext ctx, IReadOnlyList<Account> accounts, IReadOnlyList<Security> securities, InvestmentTxn? existing)
    {
        _ctx = ctx;
        _existing = existing;
        Accounts = accounts.Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList();
        Securities = [new SecurityOption(null, "None"), .. securities.Select(s => new SecurityOption(s, s.Symbol is null ? s.Name : $"{s.Symbol} · {s.Name}"))];
        Account = Accounts.FirstOrDefault(a => a.Id == existing?.AccountId) ?? Accounts.FirstOrDefault();
        Security = Securities.FirstOrDefault(s => s.Security?.Id == existing?.SecurityId && existing?.SecurityId is not null) ?? Securities.ElementAtOrDefault(1) ?? Securities[0];
        Type = existing?.Type ?? InvestmentTxnType.Buy;
        Date = (existing?.Date ?? WorkspaceContext.Today).ToDateTime(TimeOnly.MinValue);
        if (existing is null) return;
        Quantity = existing.Quantity == 0 ? "" : existing.Quantity.ToString("0.########", CultureInfo.InvariantCulture);
        Price = existing.Price == 0 ? "" : existing.Price.ToString("0.########", CultureInfo.InvariantCulture);
        Amount = existing.Amount == 0 ? "" : existing.Amount.ToString("0.00", CultureInfo.InvariantCulture);
        Fees = existing.Fees.ToString("0.00", CultureInfo.InvariantCulture);
        AcquiredOn = existing.AcquiredOn?.ToDateTime(TimeOnly.MinValue);
        Notes = existing.Notes ?? "";
    }

    public override string Title => _existing is null ? "Record investment activity" : "Edit investment activity";
    public override double DialogWidth => 560;
    public IReadOnlyList<AccountOption> Accounts { get; }
    public IReadOnlyList<SecurityOption> Securities { get; }
    public InvestmentTxnType[] Types { get; } = Enum.GetValues<InvestmentTxnType>();

    [ObservableProperty] public partial AccountOption? Account { get; set; }
    [ObservableProperty] public partial SecurityOption Security { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesShares), nameof(UsesPrice), nameof(UsesAmount), nameof(UsesFees), nameof(UsesAcquired), nameof(QuantityLabel), nameof(AmountLabel), nameof(Hint))]
    public partial InvestmentTxnType Type { get; set; }
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string Quantity { get; set; } = "";
    [ObservableProperty] public partial string Price { get; set; } = "";
    [ObservableProperty] public partial string Amount { get; set; } = "";
    [ObservableProperty] public partial string Fees { get; set; } = "0.00";
    [ObservableProperty] public partial DateTime? AcquiredOn { get; set; }
    [ObservableProperty] public partial string Notes { get; set; } = "";

    public bool UsesShares => Type is InvestmentTxnType.Buy or InvestmentTxnType.Sell or InvestmentTxnType.Split or InvestmentTxnType.ShareTransferIn or InvestmentTxnType.ShareTransferOut;
    public bool UsesPrice => Type is InvestmentTxnType.Buy or InvestmentTxnType.Sell;
    public bool UsesFees => Type is InvestmentTxnType.Buy or InvestmentTxnType.Sell;
    public bool UsesAmount => !UsesShares || Type == InvestmentTxnType.ShareTransferIn;
    public bool UsesAcquired => Type == InvestmentTxnType.ShareTransferIn;
    public string QuantityLabel => Type == InvestmentTxnType.Split ? "Split ratio (2 = 2-for-1)" : "Shares";
    public string AmountLabel => Type == InvestmentTxnType.ShareTransferIn ? "Total cost basis" : "Amount";
    public string Hint => Type switch
    {
        InvestmentTxnType.Buy => "Cost basis includes fees. The purchase is paid from this account's cash.",
        InvestmentTxnType.Sell => "Shares are taken from the oldest lots first (FIFO). Proceeds are net of fees.",
        InvestmentTxnType.ShareTransferIn => "Shares moved in from another broker keep their original cost and acquisition date.",
        InvestmentTxnType.ExternalContribution => "Money added from outside your tracked accounts, such as a payroll 401(k) deferral or employer match. It is not counted as income.",
        InvestmentTxnType.ExternalWithdrawal => "Money taken out to somewhere outside your tracked accounts.",
        InvestmentTxnType.Split => "Multiplies shares held; total cost basis is unchanged.",
        _ => "",
    };

    private static decimal? Num(string s) =>
        string.IsNullOrWhiteSpace(s) ? 0 : decimal.TryParse(s.Replace(",", "").Replace("$", "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        if (Account?.Id is not Guid accountId) { Error = "Choose the account."; return; }
        var qty = Num(Quantity);
        var price = Num(Price);
        var amount = Num(Amount);
        var fees = Num(Fees);
        if (qty is null || price is null || amount is null || fees is null) { Error = "Enter numbers only, for example 12.5 or 1,250.00."; return; }
        var t = new InvestmentTxn(_existing?.Id ?? Guid.CreateVersion7(), accountId, Security.Security?.Id, DateOnly.FromDateTime(Date ?? DateTime.Today), Type,
            UsesShares ? qty.Value : 0, UsesPrice ? price.Value : 0, UsesAmount ? MoneyMath.Round(amount.Value) : 0, UsesFees ? MoneyMath.Round(fees.Value) : 0,
            UsesAcquired && AcquiredOn is DateTime a ? DateOnly.FromDateTime(a) : null, _existing?.Picks, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
        var errors = InvestmentService.Validate(t);
        if (errors.Count > 0) { Error = string.Join(" ", errors); return; }

        // Refuse a sale that would oversell; the lot engine would otherwise skip it and report a problem.
        if (Type is InvestmentTxnType.Sell or InvestmentTxnType.ShareTransferOut)
        {
            var others = (await _ctx.Investments.Store.TransactionsAsync([accountId])).Where(x => x.Id != t.Id).ToList();
            if (LotEngine.Replay(others.Append(t)).Problems.Count > LotEngine.Replay(others).Problems.Count) { Error = "That's more shares than this account held on that date. Check for a missing purchase or split."; return; }
        }
        IsBusy = true;
        try
        {
            await _ctx.Investments.Store.SaveTransactionAsync(t);
            Close(true);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class SecurityDialog : DialogViewModel
{
    private readonly Security? _existing;

    public SecurityDialog(Security? existing, bool watch)
    {
        _existing = existing;
        Symbol = existing?.Symbol ?? "";
        Name = existing?.Name ?? "";
        AssetClass = existing?.AssetClass ?? Domain.Investments.AssetClass.Etf;
        Watch = watch;
    }

    public override string Title => _existing is null ? "Add security" : "Edit security";
    public AssetClass[] AssetClasses { get; } = Enum.GetValues<AssetClass>();
    public Security? Result { get; private set; }
    [ObservableProperty] public partial string Symbol { get; set; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial AssetClass AssetClass { get; set; }
    [ObservableProperty] public partial bool Watch { get; set; }

    [RelayCommand]
    private void Save()
    {
        Error = null;
        string? symbol = null;
        if (!string.IsNullOrWhiteSpace(Symbol))
        {
            try { symbol = new TickerSymbol(Symbol).Value; }
            catch (ArgumentException ex) { Error = ex.Message.Split(" (Parameter")[0]; return; }
        }
        var name = string.IsNullOrWhiteSpace(Name) ? symbol : Name.Trim();
        if (name is null || name.Length > 120) { Error = "Enter a ticker or a name (up to 120 characters)."; return; }
        Result = new Security(_existing?.Id ?? Guid.CreateVersion7(), symbol, name, AssetClass);
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class PriceDialog : DialogViewModel
{
    private readonly Security _security;

    public PriceDialog(Security security, decimal? current)
    {
        _security = security;
        PriceText = current?.ToString("0.00##", CultureInfo.InvariantCulture) ?? "";
        Date = DateTime.Today;
    }

    public override string Title => $"Price for {_security.Symbol ?? _security.Name}";
    public string Explanation => "Prices you enter are used instead of downloaded quotes for the same date, and are never overwritten by a refresh.";
    [ObservableProperty] public partial string PriceText { get; set; }
    [ObservableProperty] public partial DateTime? Date { get; set; }
    public decimal ParsedPrice { get; private set; }
    public DateOnly SelectedDate => DateOnly.FromDateTime(Date ?? DateTime.Today);

    [RelayCommand]
    private void Save()
    {
        var p = MoneyMath.ParseUserAmount(PriceText);
        if (p is null or <= 0) { Error = "Enter a price greater than zero."; return; }
        if (SelectedDate > WorkspaceContext.Today) { Error = "The price date can't be in the future."; return; }
        ParsedPrice = p.Value;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}
