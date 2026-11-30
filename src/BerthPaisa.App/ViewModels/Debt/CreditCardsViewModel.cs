// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.ObjectModel;
using System.Globalization;
using BerthPaisa.App.Controls;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Debt;

public sealed record CardTileVm(CardOverview O, int Index)
{
    private static readonly string[][] Gradients = [["#1F2A44", "#3B4F7A"], ["#0E5E6F", "#2E8A99"], ["#5A2D6B", "#8E4FA8"], ["#6B3A1F", "#A8642E"], ["#1F4D2E", "#3E8C58"], ["#2D2D33", "#55555E"]];
    public string Name => O.Account.Name;
    public string Issuer => O.Terms?.Issuer ?? O.Account.Institution ?? "Card";
    public string Last4 => O.Account.Last4 is null ? "" : "•••• " + O.Account.Last4;
    public string Network => O.Terms?.Network ?? "";
    public decimal Owed => O.Owed;
    public string LimitText => O.Limit is decimal l ? $"of {MoneyMath.Format(l, whole: true)}" : "no limit set";
    public double Utilization => (double)O.Utilization;
    public string UtilizationText => O.Limit is null ? "Set a limit to see utilization" : $"{MoneyMath.FormatPercent(O.Utilization, 0)} used";
    public bool HighUtilization => O.Utilization >= 0.3m;
    public string GradientStart => Gradients[Index % Gradients.Length][0];
    public string GradientEnd => Gradients[Index % Gradients.Length][1];
    public string DueText => O.Terms?.PaymentDueDay is int d ? $"Due on the {d}{Suffix(d)}" : "Add the due date";

    public Avalonia.Media.IBrush Background => new Avalonia.Media.LinearGradientBrush
    {
        StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
        EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
        GradientStops = [new(Avalonia.Media.Color.Parse(GradientStart), 0), new(Avalonia.Media.Color.Parse(GradientEnd), 1)],
    };
    private static string Suffix(int n) => n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
}

public sealed record PayoffOptionVm(string Label, string Months, decimal Interest, decimal TotalPaid, string Note);

public sealed record PaymentVm(string Date, decimal Amount);

public sealed partial class CreditCardsViewModel : WorkspacePageViewModel
{
    public CreditCardsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Credit Cards";

    [ObservableProperty] public partial IReadOnlyList<CardTileVm> Cards { get; set; } = [];
    [ObservableProperty] public partial CardTileVm? Selected { get; set; }
    [ObservableProperty] public partial decimal TotalOwed { get; set; }
    [ObservableProperty] public partial decimal TotalLimit { get; set; }
    [ObservableProperty] public partial decimal OverallUtilization { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    // Selected card detail
    [ObservableProperty] public partial IReadOnlyList<LineSeries> BalanceHistory { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<PayoffOptionVm> PayoffOptions { get; set; } = [];
    [ObservableProperty] public partial string PayoffPayment { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> Facts { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<PaymentVm> Payments { get; set; } = [];

    partial void OnSelectedChanged(CardTileVm? value)
    {
        if (value is not null) _ = LoadDetailAsync(value);
    }

    protected override async Task LoadAsync()
    {
        var cards = await Ctx.Debt.CardsAsync(Ctx.Scope);
        Cards = cards.Select((c, i) => new CardTileVm(c, i)).ToList();
        IsEmpty = Cards.Count == 0;
        TotalOwed = cards.Sum(c => Math.Max(0, c.Owed));
        TotalLimit = cards.Sum(c => c.Limit ?? 0);
        OverallUtilization = CardMath.Utilization(TotalOwed, TotalLimit > 0 ? TotalLimit : null);
        Selected = Cards.FirstOrDefault(c => c.O.Account.Id == Selected?.O.Account.Id) ?? Cards.FirstOrDefault();
    }

    private async Task LoadDetailAsync(CardTileVm card)
    {
        var o = card.O;
        var t = WorkspaceContext.Today;
        var history = await Ctx.Store.BalanceHistoryAsync(o.Account.Id, t.AddMonths(-12), t);
        BalanceHistory = [new LineSeries("Amount owed", history.Select(p => new ChartPoint(p.Date, NetWorth.Owed(p.Balance))).ToList(), "Bp.Liability")];
        var facts = new List<string>();
        if (o.Terms is { } terms)
        {
            facts.Add($"Purchase APR {MoneyMath.FormatPercent(terms.PurchaseApr, 2)}" + (terms.IntroApr is decimal ia && terms.IntroAprEnds is DateOnly ie && t < ie ? $" (intro {MoneyMath.FormatPercent(ia, 2)} until {ie:MMM d, yyyy})" : ""));
            if (terms.CashAdvanceApr is decimal ca) facts.Add($"Cash-advance APR {MoneyMath.FormatPercent(ca, 2)}");
            if (terms.PenaltyApr is decimal pa) facts.Add($"Penalty APR {MoneyMath.FormatPercent(pa, 2)}");
            if (terms.StatementBalance is decimal sb) facts.Add($"Statement balance {MoneyMath.Format(sb)}" + (terms.StatementDate is DateOnly sd ? $" (closed {sd:MMM d})" : ""));
            if (terms.MinimumPaymentDue is decimal md) facts.Add($"Minimum due {MoneyMath.Format(md)}");
            if (terms.AnnualFee > 0) facts.Add($"Annual fee {MoneyMath.Format(terms.AnnualFee)}" + (terms.AnnualFeeMonth is int m ? $" in {CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m)}" : ""));
            facts.Add(terms.RewardKind switch
            {
                RewardKind.Cashback => $"Cash back {MoneyMath.FormatPercent(terms.BaseRewardRate, 1)} base",
                RewardKind.Points => $"{terms.BaseRewardRate:0.##}x points base, valued at {terms.PointValueCents:0.##}¢ each (your estimate)",
                RewardKind.Miles => $"{terms.BaseRewardRate:0.##}x miles base, valued at {terms.PointValueCents:0.##}¢ each (your estimate)",
                _ => "No rewards",
            });
        }
        Facts = facts;
        Payments = o.Payments.Select(p => new PaymentVm(p.Date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture), p.Amount)).ToList();
        var fixedPay = o.Terms?.MinimumPaymentDue is decimal min2 ? Math.Max(min2 * 3, 100m) : Math.Max(100m, MoneyMath.Round(o.Owed / 12m));
        PayoffPayment = fixedPay.ToString("0.00", CultureInfo.InvariantCulture);
        ComputePayoff();
    }

    [RelayCommand]
    private void ComputePayoff()
    {
        var o = Selected?.O;
        if (o is null || o.Owed <= 0)
        {
            PayoffOptions = [];
            return;
        }
        var apr = o.Terms?.AprOn(WorkspaceContext.Today) ?? 0;
        var rule = o.Terms?.MinimumRule ?? new MinimumPaymentRule();
        var options = new List<PayoffOptionVm>();
        void Add(string label, PayoffResult r) => options.Add(new PayoffOptionVm(label,
            r.NeverPaysOff ? "Never at this payment" : $"{r.Months} month(s)", r.TotalInterest, r.TotalPaid,
            r.NeverPaysOff ? "The payment doesn't cover the monthly interest." : ""));
        Add("Minimum payment only", CardMath.Simulate(o.Owed, apr, null, rule));
        if (MoneyMath.ParseUserAmount(PayoffPayment) is decimal p and > 0) Add($"{MoneyMath.Format(p)} per month", CardMath.Simulate(o.Owed, apr, p, null));
        Add("Pay in full now", new PayoffResult(0, 0, o.Owed, [], false, "Pay in full"));
        PayoffOptions = options;
    }

    [RelayCommand]
    private async Task EditTermsAsync()
    {
        if (Selected is null) return;
        var dlg = new CardTermsDialog(Selected.O.Account, Selected.O.Terms);
        if (!await Ctx.Main.ShowDialogAsync(dlg) || dlg.Result is null) return;
        await Ctx.Debt.Store.SaveCardTermsAsync(dlg.Result);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task AddBenefitAsync()
    {
        if (Selected is null) return;
        var dlg = new BenefitDialog(Selected.O.Account.Id, null);
        if (await Ctx.Main.ShowDialogAsync(dlg) && dlg.Result is not null) { await Ctx.Debt.Store.SaveBenefitAsync(dlg.Result); await RefreshAsync(); }
    }

    [RelayCommand]
    private async Task EditBenefitAsync(CardBenefit b)
    {
        var dlg = new BenefitDialog(b.AccountId, b);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        if (dlg.Delete) await Ctx.Debt.Store.DeleteBenefitAsync(b.Id);
        else if (dlg.Result is not null) await Ctx.Debt.Store.SaveBenefitAsync(dlg.Result);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task CompareOffersAsync()
    {
        var t = WorkspaceContext.Today;
        var cats = (await Ctx.Store.CategoriesAsync(Ctx.Scope, true)).ToDictionary(c => c.Id);
        var usage = await Ctx.Store.SpendingByCategoryAsync(Ctx.Scope, t.AddMonths(-12), t, Ctx.CashFlowOptions.PersonalSpendingExcludesOthersShare);
        var profile = usage.GroupBy(u => u.CategoryId != Guid.Empty && cats.TryGetValue(u.CategoryId, out var c) ? (c.ParentId is Guid p && cats.TryGetValue(p, out var pc) ? pc.Name : c.Name) : "Other")
            .Select(g => (g.Key, Amount: MoneyMath.Round(g.Sum(x => x.Amount)))).Where(x => x.Amount > 0).OrderByDescending(x => x.Amount).ToList();
        await Ctx.Main.ShowDialogAsync(new OfferComparisonDialog(profile, Cards.Select(c => c.O).ToList()));
    }

    [RelayCommand]
    private void ShowTransactions() { if (Selected is not null) Shell.Navigate("transactions", new TransactionsNavigation { AccountId = Selected.O.Account.Id }); }

    [RelayCommand] private void AddCard() => Shell.Navigate("accounts");
}

public sealed partial class CardTermsDialog : DialogViewModel
{
    private readonly Account _account;

    public CardTermsDialog(Account account, CreditCardTerms? t)
    {
        _account = account;
        static string P(decimal? v) => v is decimal d ? (d * 100m).ToString("0.###", CultureInfo.InvariantCulture) : "";
        static string M(decimal? v) => v?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        Issuer = t?.Issuer ?? account.Institution ?? "";
        Network = t?.Network ?? "";
        PurchaseApr = P(t?.PurchaseApr);
        CashApr = P(t?.CashAdvanceApr);
        PenaltyApr = P(t?.PenaltyApr);
        IntroApr = P(t?.IntroApr);
        IntroEnds = t?.IntroAprEnds?.ToDateTime(TimeOnly.MinValue);
        ClosingDay = t?.StatementClosingDay?.ToString(CultureInfo.InvariantCulture) ?? "";
        DueDay = t?.PaymentDueDay?.ToString(CultureInfo.InvariantCulture) ?? "";
        StatementBalance = M(t?.StatementBalance);
        StatementDate = t?.StatementDate?.ToDateTime(TimeOnly.MinValue);
        MinimumDue = M(t?.MinimumPaymentDue);
        MinFloor = M(t?.MinimumRule.Floor ?? 25m);
        MinPercent = P(t?.MinimumRule.Percent ?? 0.01m);
        AnnualFee = M(t?.AnnualFee ?? 0);
        RewardKind = t?.RewardKind ?? Domain.Debt.RewardKind.None;
        BaseRate = t is null ? "" : t.RewardKind == Domain.Debt.RewardKind.Cashback ? P(t.BaseRewardRate) : t.BaseRewardRate.ToString("0.##", CultureInfo.InvariantCulture);
        PointValue = (t?.PointValueCents ?? 1m).ToString("0.##", CultureInfo.InvariantCulture);
        Rules = t is null ? "" : string.Join(", ", t.RewardRules.Select(r => $"{r.Category}={(t.RewardKind == Domain.Debt.RewardKind.Cashback ? (r.Rate * 100m).ToString("0.##", CultureInfo.InvariantCulture) : r.Rate.ToString("0.##", CultureInfo.InvariantCulture))}"));
        PaidInFull = t?.PaidInFullLastCycle ?? true;
        Notes = t?.Notes ?? "";
    }

    public override string Title => $"{_account.Name} terms";
    public override double DialogWidth => 620;
    public RewardKind[] RewardKinds { get; } = Enum.GetValues<RewardKind>();
    public CreditCardTerms? Result { get; private set; }

    [ObservableProperty] public partial string Issuer { get; set; }
    [ObservableProperty] public partial string Network { get; set; }
    [ObservableProperty] public partial string PurchaseApr { get; set; }
    [ObservableProperty] public partial string CashApr { get; set; }
    [ObservableProperty] public partial string PenaltyApr { get; set; }
    [ObservableProperty] public partial string IntroApr { get; set; }
    [ObservableProperty] public partial DateTime? IntroEnds { get; set; }
    [ObservableProperty] public partial string ClosingDay { get; set; }
    [ObservableProperty] public partial string DueDay { get; set; }
    [ObservableProperty] public partial string StatementBalance { get; set; }
    [ObservableProperty] public partial DateTime? StatementDate { get; set; }
    [ObservableProperty] public partial string MinimumDue { get; set; }
    [ObservableProperty] public partial string MinFloor { get; set; }
    [ObservableProperty] public partial string MinPercent { get; set; }
    [ObservableProperty] public partial string AnnualFee { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPoints), nameof(RateLabel))] public partial RewardKind RewardKind { get; set; }
    [ObservableProperty] public partial string BaseRate { get; set; }
    [ObservableProperty] public partial string PointValue { get; set; }
    [ObservableProperty] public partial string Rules { get; set; }
    [ObservableProperty] public partial bool PaidInFull { get; set; }
    [ObservableProperty] public partial string Notes { get; set; }

    public bool IsPoints => RewardKind is Domain.Debt.RewardKind.Points or Domain.Debt.RewardKind.Miles;
    public string RateLabel => IsPoints ? "Base points per $1" : "Base cash back %";

    [RelayCommand]
    private void Save()
    {
        Error = null;
        decimal? Pct(string s, string name)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (!decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) { Error ??= $"{name} must be a number."; return null; }
            return v / 100m;
        }
        int? Day(string s, string name)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) || d is < 1 or > 31) { Error ??= $"{name} must be a day from 1 to 31."; return null; }
            return d;
        }
        var apr = Pct(PurchaseApr, "Purchase APR") ?? 0;
        var rules = new List<RewardRule>();
        foreach (var part in Rules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length != 2 || !decimal.TryParse(kv[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var r)) { Error = "Category rewards look like: Dining=3, Groceries=2"; return; }
            rules.Add(new RewardRule(kv[0], IsPoints ? r : r / 100m));
        }
        var baseRate = decimal.TryParse(BaseRate, NumberStyles.Number, CultureInfo.InvariantCulture, out var br) ? (IsPoints ? br : br / 100m) : 0;
        var terms = new CreditCardTerms(_account.Id, Blank(Issuer), Blank(Network), apr, Pct(CashApr, "Cash APR"), Pct(PenaltyApr, "Penalty APR"), Pct(IntroApr, "Intro APR"),
            IntroEnds is null ? null : DateOnly.FromDateTime(IntroEnds.Value), Day(ClosingDay, "Closing day"), Day(DueDay, "Due day"),
            MoneyMath.ParseUserAmount(StatementBalance), StatementDate is null ? null : DateOnly.FromDateTime(StatementDate.Value), MoneyMath.ParseUserAmount(MinimumDue),
            new MinimumPaymentRule(MoneyMath.ParseUserAmount(MinFloor) ?? 25m, Pct(MinPercent, "Minimum %") ?? 0.01m, true),
            MoneyMath.ParseUserAmount(AnnualFee) ?? 0, null, RewardKind, baseRate, decimal.TryParse(PointValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var pv) ? pv : 1m,
            rules, PaidInFull, Blank(Notes));
        if (Error is not null) return;
        var errors = DebtService.Validate(terms);
        if (errors.Count > 0) { Error = string.Join(" ", errors); return; }
        Result = terms;
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed partial class BenefitDialog : DialogViewModel
{
    private readonly Guid _account;
    private readonly CardBenefit? _existing;

    public BenefitDialog(Guid account, CardBenefit? existing)
    {
        _account = account;
        _existing = existing;
        Name = existing?.Name ?? "";
        Value = existing?.AnnualValue.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        Used = existing?.UsedThisYear.ToString("0.00", CultureInfo.InvariantCulture) ?? "0.00";
    }

    public override string Title => _existing is null ? "Add benefit or credit" : "Edit benefit";
    public bool CanDelete => _existing is not null;
    public bool Delete { get; private set; }
    public CardBenefit? Result { get; private set; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Value { get; set; }
    [ObservableProperty] public partial string Used { get; set; }

    [RelayCommand]
    private void Save()
    {
        var v = MoneyMath.ParseUserAmount(Value);
        var u = MoneyMath.ParseUserAmount(Used) ?? 0;
        if (string.IsNullOrWhiteSpace(Name) || v is null or < 0) { Error = "Enter a name and the yearly value you'd realistically use."; return; }
        Result = new CardBenefit(_existing?.Id ?? Guid.CreateVersion7(), _account, Name.Trim(), v.Value, u, true);
        Close(true);
    }

    [RelayCommand] private void Remove() { Delete = true; Close(true); }
    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class OfferRowVm : ObservableObject
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Fee { get; set; } = "0";
    [ObservableProperty] public partial RewardKind Kind { get; set; } = RewardKind.Cashback;
    [ObservableProperty] public partial string BaseRate { get; set; } = "1";
    [ObservableProperty] public partial string PointValue { get; set; } = "1";
    [ObservableProperty] public partial string Rules { get; set; } = "";
    [ObservableProperty] public partial string Credits { get; set; } = "0";
    [ObservableProperty] public partial string Bonus { get; set; } = "0";
}

public sealed record OfferResultVm(string Name, decimal Rewards, decimal Credits, decimal Fee, decimal NetAnnual, decimal NetFirstYear, string Details);

public sealed partial class OfferComparisonDialog : DialogViewModel
{
    public OfferComparisonDialog(IReadOnlyList<(string Category, decimal Amount)> profile, IReadOnlyList<CardOverview> existing)
    {
        foreach (var (c, a) in profile) Spending.Add(new SpendRowVm { Category = c, Amount = a.ToString("0", CultureInfo.InvariantCulture) });
        if (Spending.Count == 0) Spending.Add(new SpendRowVm { Category = "Everything", Amount = "12000" });
        foreach (var e in existing.Where(e => e.Terms is not null).Take(2))
        {
            var t = e.Terms!;
            Offers.Add(new OfferRowVm
            {
                Name = e.Account.Name, Fee = t.AnnualFee.ToString("0", CultureInfo.InvariantCulture), Kind = t.RewardKind,
                BaseRate = (t.RewardKind == RewardKind.Cashback ? t.BaseRewardRate * 100m : t.BaseRewardRate).ToString("0.##", CultureInfo.InvariantCulture),
                PointValue = t.PointValueCents.ToString("0.##", CultureInfo.InvariantCulture),
                Rules = string.Join(", ", t.RewardRules.Select(r => $"{r.Category}={(t.RewardKind == RewardKind.Cashback ? r.Rate * 100m : r.Rate):0.##}")),
            });
        }
        while (Offers.Count < 2) Offers.Add(new OfferRowVm { Name = Offers.Count == 0 ? "Card A" : "Card B" });
    }

    public override string Title => "Compare card offers";
    public override double DialogWidth => 820;
    public ObservableCollection<SpendRowVm> Spending { get; } = [];
    public ObservableCollection<OfferRowVm> Offers { get; } = [];
    public RewardKind[] RewardKinds { get; } = [RewardKind.Cashback, RewardKind.Points, RewardKind.Miles];
    [ObservableProperty] public partial IReadOnlyList<OfferResultVm> Results { get; set; } = [];

    [RelayCommand] private void AddOffer() => Offers.Add(new OfferRowVm { Name = $"Card {(char)('A' + Offers.Count)}" });

    [RelayCommand]
    private void Calculate()
    {
        Error = null;
        var spend = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Spending)
            if (MoneyMath.ParseUserAmount(s.Amount) is decimal a && a > 0 && !string.IsNullOrWhiteSpace(s.Category)) spend[s.Category.Trim()] = a;
        var results = new List<OfferResultVm>();
        foreach (var o in Offers)
        {
            static decimal N(string s) => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var isCash = o.Kind == RewardKind.Cashback;
            var rules = new List<RewardRule>();
            foreach (var part in o.Rules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
                if (kv.Length == 2 && decimal.TryParse(kv[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var r)) rules.Add(new RewardRule(kv[0], isCash ? r / 100m : r));
                else { Error = $"{o.Name}: category rewards look like Dining=3, Groceries=2"; return; }
            }
            var v = CardMath.ValueOffer(new CardMath.OfferInput(o.Name, N(o.Fee), o.Kind, isCash ? N(o.BaseRate) / 100m : N(o.BaseRate), N(o.PointValue), rules, N(o.Credits), N(o.Bonus)), spend);
            results.Add(new OfferResultVm(v.Name, v.Rewards, v.Credits, v.AnnualFee, v.NetAnnual, v.NetFirstYear, string.Join("\n", v.Lines)));
        }
        Results = results.OrderByDescending(r => r.NetAnnual).ToList();
    }

    [RelayCommand] private void Done() => Close(true);
}

public sealed partial class SpendRowVm : ObservableObject
{
    [ObservableProperty] public partial string Category { get; set; } = "";
    [ObservableProperty] public partial string Amount { get; set; } = "0";
}
