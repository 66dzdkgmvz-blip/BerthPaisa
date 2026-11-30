// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Application.PublicData;
using BerthPaisa.Application.Settings;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Domain.Planning;

namespace BerthPaisa.Application.Notifications;

public enum NotificationSeverity { Info, Warning }

/// <summary>An in-app notice. <see cref="Key"/> identifies this specific occurrence so dismissing it doesn't hide future ones.</summary>
public sealed record AppNotification(string Key, string Kind, NotificationSeverity Severity, string Title, string Detail, DateOnly? Date, string? Page);

public interface INotificationStateStore
{
    Task<IReadOnlySet<string>> DismissedAsync();
    Task DismissAsync(string key);
    Task ResetAsync();
}

public static class NotificationKinds
{
    public const string Bills = "bills";
    public const string LowBalance = "low-balance";
    public const string CardDue = "card-due";
    public const string Budgets = "budgets";
    public const string Backup = "backup";
    public const string StaleData = "stale-data";

    public static readonly IReadOnlyList<(string Kind, string Name)> All =
    [
        (Bills, "Bills due soon or overdue"),
        (LowBalance, "Cash forecast below your low-balance threshold"),
        (CardDue, "Credit card payments due soon"),
        (Budgets, "Budgets over their limit"),
        (Backup, "Backup reminders"),
        (StaleData, "Public benchmark data out of date"),
    ];

    public static bool Enabled(WorkspaceSettings s, string kind) => !s.NotificationKinds.TryGetValue(kind, out var on) || on;
}

/// <summary>
/// In-app notification center. Notices are computed on demand from local data only; nothing is sent to the operating system or the network
/// (threat model T17: no OS notifications, which could show financial details on the lock screen).
/// </summary>
public sealed class NotificationService(PlanningService planning, DebtService debt, PublicDataService publicData, INotificationStateStore state, Func<DateOnly> today)
{
    public INotificationStateStore State { get; } = state;

    public async Task<IReadOnlyList<AppNotification>> BuildAsync(ProfileScope scope, WorkspaceSettings s)
    {
        var t = today();
        var list = new List<AppNotification>();

        if (NotificationKinds.Enabled(s, NotificationKinds.Bills))
            foreach (var o in await planning.OccurrencesAsync(scope, t.AddDays(-30), t.AddDays(3)))
            {
                if (!o.Schedule.IsOutflow || !o.Schedule.IsActive) continue;
                if (o.State == OccurrenceState.Overdue)
                    list.Add(new($"bill:{o.Schedule.Id:N}:{o.DueDate:yyyyMMdd}", NotificationKinds.Bills, NotificationSeverity.Warning, $"{o.Schedule.Name} is overdue",
                        $"{MoneyMath.Format(o.Schedule.Amount)} was due {o.DueDate:MMM d}. Mark it paid or skipped in Bills & Cash Flow once it's handled.", o.DueDate, "cashflow"));
                else if (o.State == OccurrenceState.Upcoming && o.DueDate >= t)
                    list.Add(new($"bill:{o.Schedule.Id:N}:{o.DueDate:yyyyMMdd}", NotificationKinds.Bills, NotificationSeverity.Info,
                        $"{o.Schedule.Name} due {(o.DueDate == t ? "today" : o.DueDate.ToString("dddd, MMM d", CultureInfo.CurrentCulture))}",
                        $"{MoneyMath.Format(o.Schedule.Amount)}{(o.Schedule.AmountIsEstimate ? " (estimate)" : "")}.", o.DueDate, "cashflow"));
            }

        if (NotificationKinds.Enabled(s, NotificationKinds.LowBalance))
        {
            var f = await planning.ForecastAsync(scope, Math.Clamp(s.SafeToSpendHorizonDays, 7, 90), s.LowBalanceThreshold);
            if (f.FirstBelowThreshold is DateOnly d)
                list.Add(new($"low-balance:{d:yyyyMMdd}", NotificationKinds.LowBalance, NotificationSeverity.Warning, $"Cash may fall below {MoneyMath.Format(s.LowBalanceThreshold, whole: true)}",
                    $"Projected around {d:MMM d} from scheduled bills and income (lowest {MoneyMath.Format(f.LowestBalance)} on {f.LowestDate:MMM d}). A projection, not a guarantee.", d, "cashflow"));
        }

        if (NotificationKinds.Enabled(s, NotificationKinds.CardDue))
            foreach (var c in await debt.CardsAsync(scope))
            {
                if (c.Terms?.PaymentDueDay is not int day || c.Owed <= 0) continue;
                var due = NextDue(t, day);
                if (due.DayNumber - t.DayNumber > 5) continue;
                var paidSinceStatement = c.Terms.StatementDate is DateOnly sd && c.Payments.Where(p => p.Date > sd).Sum(p => p.Amount) >= (c.Terms.MinimumPaymentDue ?? 0.01m);
                if (paidSinceStatement) continue;
                var amount = c.PayToAvoidInterest > 0 ? $"{MoneyMath.Format(c.PayToAvoidInterest)} avoids interest" : $"{MoneyMath.Format(c.Owed)} owed";
                list.Add(new($"card:{c.Account.Id:N}:{due:yyyyMMdd}", NotificationKinds.CardDue, due.DayNumber - t.DayNumber <= 2 ? NotificationSeverity.Warning : NotificationSeverity.Info,
                    $"{c.Account.Name} payment due {due:MMM d}", amount + (c.Terms.MinimumPaymentDue is decimal m ? $"; minimum {MoneyMath.Format(m)}." : "."), due, "cards"));
            }

        if (NotificationKinds.Enabled(s, NotificationKinds.Budgets))
            foreach (var b in await planning.Store.BudgetsAsync(scope))
            {
                var v = await planning.EvaluateBudgetAsync(b, new CashFlowOptions(s.PersonalSpendingExcludesOthersShare, s.ReimbursementsAsIncome));
                var over = v.Result.Lines.Where(l => l.Status == BudgetStatus.Over).ToList();
                if (over.Count == 0) continue;
                var names = string.Join(", ", over.Take(3).Select(l => v.CategoryNames.GetValueOrDefault(l.CategoryId, "a category")));
                list.Add(new($"budget:{b.Id:N}:{v.Result.From:yyyyMMdd}", NotificationKinds.Budgets, NotificationSeverity.Warning, $"{b.Name}: {over.Count} categor{(over.Count == 1 ? "y" : "ies")} over",
                    $"{names}{(over.Count > 3 ? " and more" : "")} {(over.Count == 1 ? "is" : "are")} over the limit for this period.", null, "budgets"));
            }

        if (NotificationKinds.Enabled(s, NotificationKinds.Backup) && s.BackupReminderDays > 0)
        {
            DateOnly? last = DateTimeOffset.TryParse(s.LastBackupUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var lb) ? DateOnly.FromDateTime(lb.UtcDateTime) : null;
            if (last is null || t.DayNumber - last.Value.DayNumber >= s.BackupReminderDays)
            {
                // Keyed by week, so dismissing it quiets the reminder for a week rather than forever.
                var week = ISOWeek.GetWeekOfYear(t.ToDateTime(TimeOnly.MinValue));
                list.Add(new($"backup:{t.Year}-{week}", NotificationKinds.Backup, NotificationSeverity.Info,
                    last is null ? "No backup yet" : $"Last backup was {t.DayNumber - last.Value.DayNumber} days ago",
                    "Back up to an external drive or another location. A backup is the only way back if this computer is lost or damaged.", null, "settings:backup"));
            }
        }

        if (NotificationKinds.Enabled(s, NotificationKinds.StaleData) && s.PublicDataEnabled)
        {
            var stale = (await publicData.ViewsAsync(s.PublicDataStaleDays)).Count(v => v.IsStale && !v.UsingOverride);
            if (stale > 0)
                list.Add(new($"stale-data:{t:yyyyMMdd}", NotificationKinds.StaleData, NotificationSeverity.Info, $"{stale} rate benchmark(s) out of date",
                    "Refresh them in Loans & Financing → Rate benchmarks, or enter your own rates.", null, "loans"));
        }

        var dismissed = await State.DismissedAsync();
        return list.Where(n => !dismissed.Contains(n.Key))
            .OrderByDescending(n => n.Severity).ThenBy(n => n.Date ?? DateOnly.MaxValue).ToList();
    }

    public static DateOnly NextDue(DateOnly today, int day)
    {
        DateOnly Clamp(int y, int m) => new(y, m, Math.Min(day, DateTime.DaysInMonth(y, m)));
        var thisMonth = Clamp(today.Year, today.Month);
        if (thisMonth >= today) return thisMonth;
        var next = today.AddMonths(1);
        return Clamp(next.Year, next.Month);
    }
}
