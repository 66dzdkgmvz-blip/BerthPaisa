// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Domain.Planning;

public enum ScheduleKind { Bill, Subscription, Income, Transfer, Savings, DebtPayment }

/// <summary>
/// A planned, recurring money movement. Amount is always positive; the kind gives the direction:
/// Income → into AccountId; Bill/Subscription → out of AccountId; Transfer/Savings/DebtPayment → AccountId → ToAccountId.
/// Schedules are plans, never actual records: the forecast shows them as projections until matched to a real transaction.
/// </summary>
public sealed record Schedule(
    Guid Id,
    Guid ProfileId,
    string Name,
    ScheduleKind Kind,
    Guid AccountId,
    Guid? ToAccountId,
    Guid? CategoryId,
    decimal Amount,
    bool AmountIsEstimate,
    RecurrenceRule Rule,
    bool IsEssential,
    bool IsActive = true,
    string? Payee = null,
    int MatchWindowDays = 4)
{
    public bool IsTransferLike => Kind is ScheduleKind.Transfer or ScheduleKind.Savings or ScheduleKind.DebtPayment;
    public bool IsOutflow => Kind is not ScheduleKind.Income;

    /// <summary>Signed effect on the source account (negative = money out).</summary>
    public decimal SignedAmount => Kind == ScheduleKind.Income ? Amount : -Amount;
}

public enum OccurrenceState { Upcoming, Overdue, Matched, Skipped }

/// <summary>A persisted decision about one occurrence (the user marked it paid, matched it or skipped it).</summary>
public sealed record OccurrenceResolution(Guid ScheduleId, DateOnly DueDate, OccurrenceState State, Guid? TransactionId);

public sealed record Occurrence(Schedule Schedule, DateOnly DueDate, OccurrenceState State, Guid? MatchedTransactionId, bool AutoMatched);

/// <summary>An actual transaction considered for matching against scheduled occurrences.</summary>
public sealed record ActualForMatching(Guid TransactionId, Guid AccountId, DateOnly Date, decimal Amount, string? Payee, TransactionKind Kind);

public static class Reconciliation
{
    /// <summary>
    /// Expands schedules into occurrences within [from, to] and resolves each one:
    ///  1. A persisted resolution (paid/matched/skipped) wins.
    ///  2. Otherwise an actual transaction in the same account, same direction, matching amount (exact, or within
    ///     ±25% for estimated amounts) dated within the match window, and with a similar payee if one is set, auto-matches.
    ///     Each transaction can satisfy at most one occurrence. This prevents counting a bill twice once it is paid.
    ///  3. Otherwise the occurrence is Upcoming (or Overdue if its date has passed).
    /// </summary>
    public static IReadOnlyList<Occurrence> Resolve(IEnumerable<Schedule> schedules, DateOnly from, DateOnly to, DateOnly today,
        IEnumerable<OccurrenceResolution> resolutions, IEnumerable<ActualForMatching> actuals)
    {
        var res = resolutions.ToDictionary(r => (r.ScheduleId, r.DueDate));
        var used = new HashSet<Guid>(res.Values.Where(r => r.TransactionId is not null).Select(r => r.TransactionId!.Value));
        var actualList = actuals.OrderBy(a => a.Date).ToList();
        var result = new List<Occurrence>();

        foreach (var s in schedules.Where(s => s.IsActive))
        {
            foreach (var due in s.Rule.Occurrences(from, to))
            {
                if (res.TryGetValue((s.Id, due), out var r))
                {
                    result.Add(new Occurrence(s, due, r.State, r.TransactionId, false));
                    continue;
                }
                var match = actualList.FirstOrDefault(a => !used.Contains(a.TransactionId) && Matches(s, due, a));
                if (match is not null)
                {
                    used.Add(match.TransactionId);
                    result.Add(new Occurrence(s, due, OccurrenceState.Matched, match.TransactionId, true));
                    continue;
                }
                result.Add(new Occurrence(s, due, due < today ? OccurrenceState.Overdue : OccurrenceState.Upcoming, null, false));
            }
        }
        return result.OrderBy(o => o.DueDate).ThenBy(o => o.Schedule.Name).ToList();
    }

    public static bool Matches(Schedule s, DateOnly due, ActualForMatching a)
    {
        if (a.AccountId != s.AccountId) return false;
        if (Math.Abs(a.Date.DayNumber - due.DayNumber) > s.MatchWindowDays) return false;
        if (Math.Sign(a.Amount) != Math.Sign(s.SignedAmount)) return false;
        if (s.IsTransferLike != (a.Kind == TransactionKind.Transfer)) return false;
        var amount = Math.Abs(a.Amount);
        var ok = s.AmountIsEstimate ? amount >= s.Amount * 0.75m && amount <= s.Amount * 1.25m : amount == s.Amount;
        if (!ok) return false;
        if (!string.IsNullOrWhiteSpace(s.Payee) && !string.IsNullOrWhiteSpace(a.Payee))
        {
            var p1 = DuplicateDetection.NormalizePayee(s.Payee);
            var p2 = DuplicateDetection.NormalizePayee(a.Payee);
            if (!(p1 == p2 || p2.StartsWith(p1, StringComparison.Ordinal) || p1.StartsWith(p2, StringComparison.Ordinal) || DuplicateDetection.Similarity(p1, p2) >= 0.6))
                return false;
        }
        return true;
    }
}
