// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Planning;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Workspaces;

namespace BerthPaisa.App.Services;

/// <summary>
/// Seeds the isolated demo workspace with fictional data: a household with checking, savings, a credit card, a car loan and a brokerage
/// account, six months of everyday transactions, bills, a budget, goals and holdings. Every name is invented. Only ever called for a
/// workspace created with isDemo = true, and it goes through the normal services so the demo obeys the same rules as real data.
/// </summary>
public static class DemoSeeder
{
    public static async Task SeedAsync(WorkspaceSession session)
    {
        if (!session.Summary.IsDemo) throw new InvalidOperationException("Demo data can only be added to the demo workspace.");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var store = new SqliteLedgerStore(session);
        var ledger = new LedgerService(store, () => today);
        var me = await ledger.EnsurePrimaryProfileAsync("Alex (demo)");
        var start = new DateOnly(today.Year, today.Month, 1).AddMonths(-6);

        var checking = await ledger.CreateAccountAsync(me.Id, "Everyday Checking", AccountType.Checking, 3200m, start, "Maple Credit Union", "4821");
        var savings = await ledger.CreateAccountAsync(me.Id, "Emergency Savings", AccountType.Savings, 8500m, start, "Maple Credit Union", "9930");
        var card = await ledger.CreateAccountAsync(me.Id, "Cashback Card", AccountType.CreditCard, 0m, start, "Northwind Bank", "1177", creditLimit: 6000m);
        var car = await ledger.CreateAccountAsync(me.Id, "Car Loan", AccountType.AutoLoan, -14200m, start, "Maple Credit Union");
        var brokerage = await ledger.CreateAccountAsync(me.Id, "Brokerage", AccountType.Investment, 2500m, start, "Example Brokerage");

        var cats = (await store.CategoriesAsync(ProfileScope.Single(me.Id))).ToDictionary(c => c.Name, c => c.Id);
        Guid C(string name) => cats[name];
        var rng = new Random(2026);
        var friend = await ledger.GetOrCreateCounterpartyAsync(me.Id, "Jordan (demo)");

        for (var m = 0; m <= 6; m++)   // six full months plus the current month to date
        {
            var month = start.AddMonths(m);
            DateOnly Day(int d) => month.AddDays(Math.Min(d, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
            bool Past(DateOnly d) => d <= today;
            async Task Add(Account a, DateOnly d, decimal amount, string payee, Guid? cat)
            {
                if (Past(d)) await ledger.SaveAsync(new TransactionDraft { AccountId = a.Id, Date = d, Amount = amount, Payee = payee, Lines = [new SplitDraft(cat, amount)] });
            }
            await Add(checking, Day(1), 2850m, "Contoso Payroll", C("Salary & wages"));
            await Add(checking, Day(15), 2850m, "Contoso Payroll", C("Salary & wages"));
            await Add(checking, Day(3), -1650m, "Lakeside Apartments", C("Rent"));
            await Add(checking, Day(9), -64.99m, "Fiberlink Internet", C("Internet"));
            await Add(checking, Day(12), -38m - rng.Next(0, 25), "City Power & Light", C("Electricity"));
            await Add(checking, Day(20), -45m, "Vista Mobile", C("Phone"));
            for (var w = 0; w < 4; w++)
            {
                await Add(card, Day(2 + w * 7), -Math.Round(80m + (decimal)rng.NextDouble() * 70m, 2), "Fresh Market", C("Groceries"));
                await Add(card, Day(5 + w * 7), -Math.Round(12m + (decimal)rng.NextDouble() * 40m, 2), w % 2 == 0 ? "Corner Bistro" : "Bean There Coffee", C(w % 2 == 0 ? "Restaurants" : "Coffee"));
                await Add(card, Day(6 + w * 7), -Math.Round(35m + (decimal)rng.NextDouble() * 15m, 2), "QuickFuel", C("Fuel"));
            }
            await Add(card, Day(18), -15.49m, "StreamFlix", C("Streaming"));
            if (Past(Day(22)))   // a dinner split with a friend, who pays back later
                await ledger.SaveAsync(new TransactionDraft
                {
                    AccountId = card.Id, Date = Day(22), Amount = -96m, Payee = "Harbor Grill",
                    Lines = [new SplitDraft(C("Restaurants"), -48m), new SplitDraft(C("Restaurants"), -48m, Owner: SplitOwner.Other, CounterpartyId: friend.Id)],
                });
            if (Past(Day(25))) await ledger.RecordReimbursementAsync(checking.Id, friend.Id, Day(25), 48m, "Dinner");
            if (Past(Day(26))) await ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = Day(26), Amount = -900m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id, Payee = "Card payment" });
            if (Past(Day(27))) await ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = Day(27), Amount = -400m, Kind = TransactionKind.Transfer, TransferAccountId = savings.Id, Payee = "Monthly savings" });
        }

        // Debt terms and a few loan payments.
        var debt = new DebtService(store, ledger, new SqliteDebtStore(session), () => today);
        await debt.Store.SaveCardTermsAsync(new CreditCardTerms(card.Id, "Northwind Bank", "Visa", 0.2299m, null, null, null, null, 24, 18, null, null, null,
            new MinimumPaymentRule(), 0m, null, RewardKind.Cashback, 0.015m, 1m, [], PaidInFullLastCycle: true));
        await debt.Store.SaveLoanAsync(new LoanTerms(car.Id, "Maple Credit Union", 18000m, 0.059m, 60, start.AddMonths(-10), start.AddMonths(-9), 347.15m, 0m, 0m, null));
        for (var m = 0; m < 6; m++)
        {
            var d = start.AddMonths(m).AddDays(4);
            if (d <= today) await debt.RecordLoanPaymentAsync(car.Id, checking.Id, d, 347.15m, null, 0m);
        }

        // Planning: bills, a budget and goals.
        var planningStore = new SqlitePlanningStore(session);
        var anchor = new DateOnly(start.Year, start.Month, 3);
        await planningStore.SaveScheduleAsync(new Schedule(Guid.CreateVersion7(), me.Id, "Rent", ScheduleKind.Bill, checking.Id, null, C("Rent"), 1650m, false, new RecurrenceRule(Frequency.Monthly, anchor), true, Payee: "Lakeside Apartments"));
        await planningStore.SaveScheduleAsync(new Schedule(Guid.CreateVersion7(), me.Id, "Internet", ScheduleKind.Bill, checking.Id, null, C("Internet"), 64.99m, false, new RecurrenceRule(Frequency.Monthly, anchor.AddDays(6)), true, Payee: "Fiberlink Internet"));
        await planningStore.SaveScheduleAsync(new Schedule(Guid.CreateVersion7(), me.Id, "Paycheck", ScheduleKind.Income, checking.Id, null, C("Salary & wages"), 2850m, false, new RecurrenceRule(Frequency.SemiMonthly, new DateOnly(start.Year, start.Month, 1), SecondDay: 15), false, Payee: "Contoso Payroll"));
        await planningStore.SaveBudgetAsync(new Budget(Guid.CreateVersion7(), me.Id, "Monthly spending", BudgetPeriod.Monthly, start, false,
            [new BudgetLine(C("Groceries"), 550m), new BudgetLine(C("Dining out"), 180m), new BudgetLine(C("Transportation"), 220m), new BudgetLine(C("Entertainment"), 40m)]));
        var planning = new PlanningService(store, ledger, planningStore, () => today);
        var options = new CashFlowOptions();
        await planning.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Emergency fund (6 months)", GoalKind.EmergencyFund, null, "months * monthly_essential_spending", 0, null, 1, 400m, savings.Id, 0, 0,
            [new GoalInput("months", "Months of essentials", 6)], []), options);
        await planning.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Summer trip", GoalKind.Travel, 2400m, null, 0, today.AddMonths(8), 2, 150m, null, 300m, 0, [], []), options);

        // Investments: two funds bought over time, with prices.
        var inv = new InvestmentService(store, new SqliteInvestmentStore(session), () => today);
        var total = new Security(Guid.CreateVersion7(), "DEMOX", "Demo Total Market Fund (fictional)", AssetClass.Etf);
        var bond = new Security(Guid.CreateVersion7(), "DEMOB", "Demo Bond Fund (fictional)", AssetClass.Bond);
        await inv.Store.SaveSecurityAsync(total, watch: true);
        await inv.Store.SaveSecurityAsync(bond, watch: true);
        for (var m = 0; m < 6; m++)
        {
            var d = start.AddMonths(m).AddDays(9);
            if (d > today) continue;
            var price = 100m + m * 2.1m;
            await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, total.Id, d, InvestmentTxnType.Buy, 3m, price));
            await inv.Store.SavePriceAsync(new PricePoint(total.Id, d, price, "manual", DateTimeOffset.UtcNow));
        }
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, bond.Id, start.AddDays(10), InvestmentTxnType.Buy, 10m, 48.5m));
        await inv.Store.SavePriceAsync(new PricePoint(bond.Id, today.AddDays(-1), 49.2m, "manual", DateTimeOffset.UtcNow));
        await inv.Store.SavePriceAsync(new PricePoint(total.Id, today.AddDays(-1), 112.4m, "manual", DateTimeOffset.UtcNow));
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, total.Id, today.AddDays(-20) < start ? start : today.AddDays(-20), InvestmentTxnType.Dividend, Amount: 9.85m));
        await new SettingsRepository(session).SetAsync(SeededKey, DateTimeOffset.UtcNow.ToString("O"));
    }

    /// <summary>Written last, so a demo whose seeding was interrupted can be detected and rebuilt.</summary>
    public const string SeededKey = "demo.seeded";
}
