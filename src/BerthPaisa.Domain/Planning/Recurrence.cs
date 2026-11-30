// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.Domain.Planning;

public enum Frequency { Once, Weekly, Biweekly, SemiMonthly, Monthly, Quarterly, SemiAnnually, Yearly }

/// <summary>
/// A recurrence anchored on a date. Monthly-style rules keep the anchor's day of month and clamp to the
/// last day of shorter months (Jan 31 → Feb 28/29 → Mar 31), without drifting.
/// Semi-monthly uses the anchor day plus <see cref="SecondDay"/> (0 = last day of month).
/// </summary>
public sealed record RecurrenceRule(Frequency Frequency, DateOnly Anchor, DateOnly? End = null, int Interval = 1, int? SecondDay = null)
{
    public IEnumerable<DateOnly> Occurrences(DateOnly from, DateOnly to)
    {
        if (to < from || to < Anchor) yield break;
        var interval = Math.Max(1, Interval);
        var last = End is { } e && e < to ? e : to;

        switch (Frequency)
        {
            case Frequency.Once:
                if (Anchor >= from && Anchor <= last) yield return Anchor;
                yield break;

            case Frequency.Weekly or Frequency.Biweekly:
            {
                var step = (Frequency == Frequency.Weekly ? 7 : 14) * interval;
                var k = from > Anchor ? (from.DayNumber - Anchor.DayNumber + step - 1) / step : 0;
                for (var d = Anchor.AddDays(k * step); d <= last; d = d.AddDays(step))
                    if (d >= from) yield return d;
                yield break;
            }

            case Frequency.SemiMonthly:
            {
                var second = SecondDay ?? 0;
                var months = MonthsBetween(Anchor, from);
                for (var i = Math.Max(0, months - 1); ; i++)
                {
                    var month = new DateOnly(Anchor.Year, Anchor.Month, 1).AddMonths(i);
                    if (month > last) yield break;
                    var a = Clamp(month, Anchor.Day);
                    var b = second == 0 ? month.AddMonths(1).AddDays(-1) : Clamp(month, second);
                    foreach (var d in a <= b ? new[] { a, b } : [b, a])
                        if (d >= Anchor && d >= from && d <= last) yield return d;
                }
            }

            default:
            {
                var stepMonths = Frequency switch
                {
                    Frequency.Monthly => 1, Frequency.Quarterly => 3, Frequency.SemiAnnually => 6, Frequency.Yearly => 12, _ => 1,
                } * interval;
                var startIndex = Math.Max(0, MonthsBetween(Anchor, from) / stepMonths - 1);
                for (var i = startIndex; ; i++)
                {
                    var month = new DateOnly(Anchor.Year, Anchor.Month, 1).AddMonths(i * stepMonths);
                    var d = Clamp(month, Anchor.Day);
                    if (d > last) yield break;
                    if (d >= from) yield return d;
                }
            }
        }
    }

    public DateOnly? Next(DateOnly onOrAfter) => Occurrences(onOrAfter, onOrAfter.AddYears(5)).Cast<DateOnly?>().FirstOrDefault();

    /// <summary>Average number of occurrences per month (used to normalise amounts to a monthly figure).</summary>
    public decimal PerMonth => Frequency switch
    {
        Frequency.Once => 0m,
        Frequency.Weekly => 52m / 12m / Math.Max(1, Interval),
        Frequency.Biweekly => 26m / 12m / Math.Max(1, Interval),
        Frequency.SemiMonthly => 2m,
        Frequency.Monthly => 1m / Math.Max(1, Interval),
        Frequency.Quarterly => 1m / 3m / Math.Max(1, Interval),
        Frequency.SemiAnnually => 1m / 6m / Math.Max(1, Interval),
        Frequency.Yearly => 1m / 12m / Math.Max(1, Interval),
        _ => 0m,
    };

    public string Describe() => Frequency switch
    {
        Frequency.Once => $"Once on {Anchor:MMM d, yyyy}",
        Frequency.Weekly => Interval == 1 ? $"Every week on {Anchor.DayOfWeek}" : $"Every {Interval} weeks on {Anchor.DayOfWeek}",
        Frequency.Biweekly => $"Every two weeks on {Anchor.DayOfWeek}",
        Frequency.SemiMonthly => $"Twice a month on the {Ordinal(Anchor.Day)} and {(SecondDay is null or 0 ? "last day" : Ordinal(SecondDay.Value))}",
        Frequency.Monthly => Interval == 1 ? $"Monthly on the {Ordinal(Anchor.Day)}" : $"Every {Interval} months on the {Ordinal(Anchor.Day)}",
        Frequency.Quarterly => $"Quarterly on the {Ordinal(Anchor.Day)}",
        Frequency.SemiAnnually => $"Every six months on the {Ordinal(Anchor.Day)}",
        Frequency.Yearly => $"Yearly on {Anchor:MMMM d}",
        _ => Frequency.ToString(),
    };

    private static DateOnly Clamp(DateOnly monthStart, int day) =>
        new(monthStart.Year, monthStart.Month, Math.Min(day, DateTime.DaysInMonth(monthStart.Year, monthStart.Month)));

    private static int MonthsBetween(DateOnly a, DateOnly b) => Math.Max(0, (b.Year - a.Year) * 12 + b.Month - a.Month);

    private static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
}
