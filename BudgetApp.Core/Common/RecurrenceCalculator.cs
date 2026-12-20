namespace BudgetApp.Core.Common;

/// <summary>
/// Single source of truth for recurring-item frequency math.
///
/// The recurring items (Expense, Income, Transfer) store a base <c>Frequency</c> unit
/// (e.g. "Weekly", "Monthly") plus an optional <c>FrequencyInterval</c> multiplier.
/// A null or non-positive interval means 1 (i.e. "every unit"), so existing data with no
/// interval keeps its original behavior. Examples:
///   Frequency="Weekly",  Interval=3 => every 21 days
///   Frequency="Monthly", Interval=2 => every 2 months
/// Empty/whitespace frequency means a one-time item (no recurrence).
/// </summary>
public static class RecurrenceCalculator
{
    /// <summary>
    /// Normalizes a null/non-positive interval to a positive multiplier (defaults to 1).
    /// </summary>
    public static int NormalizeInterval(int? interval) => interval is > 0 ? interval.Value : 1;

    /// <summary>
    /// Advances a date by one occurrence of the given frequency and interval.
    /// Unknown frequencies fall back to monthly (matching the projection engine's default).
    /// The returned date always advances past <paramref name="current"/>.
    /// </summary>
    public static DateTime NextOccurrence(DateTime current, string? frequency, int? interval)
    {
        var n = NormalizeInterval(interval);
        return frequency?.Trim().ToLower() switch
        {
            "daily" => current.AddDays(n),
            "weekly" => current.AddDays(7 * n),
            "biweekly" => current.AddDays(14 * n),
            "monthly" => current.AddMonths(n),
            "quarterly" => current.AddMonths(3 * n),
            "semiannually" => current.AddMonths(6 * n),
            "yearly" or "annually" => current.AddYears(n),
            _ => current.AddMonths(n) // Unknown frequency -> treat as monthly
        };
    }

    /// <summary>
    /// Converts a per-occurrence amount to its monthly-equivalent for budget analysis.
    /// Interval-aware: an item that occurs every N units contributes 1/N as often.
    /// Unknown/empty frequencies are assumed to already be monthly (returned unchanged).
    /// </summary>
    public static decimal NormalizeToMonthly(decimal amount, string? frequency, int? interval)
    {
        var n = NormalizeInterval(interval);
        return (frequency?.Trim().ToLower()) switch
        {
            "daily" => amount * 365m / 12m / n,     // ~365 days/year ÷ 12 months
            "weekly" => amount * 52m / 12m / n,      // 52 weeks/year ÷ 12 months
            "biweekly" => amount * 26m / 12m / n,    // 26 biweeks/year ÷ 12 months
            "monthly" => amount / n,                  // Already monthly
            "quarterly" => amount / 3m / n,           // 1 quarter = 3 months
            "semiannually" => amount / 6m / n,        // 1 half-year = 6 months
            "yearly" or "annually" => amount / 12m / n, // 12 months/year
            _ => amount                               // One-time or empty = assume monthly
        };
    }

    /// <summary>
    /// Inverse of <see cref="NormalizeToMonthly"/>: a monthly figure converted back
    /// into the per-occurrence amount for the given frequency and interval.
    /// Unknown/empty frequencies are assumed to already be monthly.
    /// </summary>
    public static decimal AmountFromMonthly(decimal monthly, string? frequency, int? interval)
    {
        var n = NormalizeInterval(interval);
        return (frequency?.Trim().ToLower()) switch
        {
            "daily" => monthly * 12m / 365m * n,
            "weekly" => monthly * 12m / 52m * n,
            "biweekly" => monthly * 12m / 26m * n,
            "monthly" => monthly * n,
            "quarterly" => monthly * 3m * n,
            "semiannually" => monthly * 6m * n,
            "yearly" or "annually" => monthly * 12m * n,
            _ => monthly
        };
    }

    /// <summary>
    /// Approximate days between occurrences. Empty/unknown frequencies use one month.
    /// </summary>
    public static decimal PeriodDays(string? frequency, int? interval)
    {
        var n = NormalizeInterval(interval);
        return (frequency?.Trim().ToLower()) switch
        {
            "daily" => n,
            "weekly" => 7m * n,
            "biweekly" => 14m * n,
            "monthly" => DaysPerMonth * n,
            "quarterly" => 3m * DaysPerMonth * n,
            "semiannually" => 6m * DaysPerMonth * n,
            "yearly" or "annually" => DaysPerYear * n,
            _ => DaysPerMonth
        };
    }

    /// <summary>
    /// Converts a per-occurrence amount to its daily-equivalent rate. Used by pantry depletion,
    /// where "6 protein shakes per week" has to become a per-day consumption rate.
    ///
    /// Deliberately divides by exact period lengths rather than routing through
    /// <see cref="NormalizeToMonthly"/> and dividing again: 7-per-week must come out as exactly
    /// 1.0/day, which the 52-weeks-per-year approximation (364 days) would miss by 0.3%.
    /// That error is invisible in a monthly budget total but shifts a run-out date by a day.
    ///
    /// Unknown/empty frequencies are assumed to already be daily (returned unchanged).
    /// </summary>
    public static decimal NormalizeToDaily(decimal amount, string? frequency, int? interval)
    {
        var n = NormalizeInterval(interval);
        return (frequency?.Trim().ToLower()) switch
        {
            "daily" => amount / n,
            "weekly" => amount / (7m * n),
            "biweekly" => amount / (14m * n),
            "monthly" => amount / (DaysPerMonth * n),
            "quarterly" => amount / (3m * DaysPerMonth * n),
            "semiannually" => amount / (6m * DaysPerMonth * n),
            "yearly" or "annually" => amount / (DaysPerYear * n),
            _ => amount / n                           // Unknown/empty = treat as daily
        };
    }

    /// <summary>Average days per year including leap years (365.25), used for daily rate math.</summary>
    public const decimal DaysPerYear = 365.25m;

    /// <summary>Average days per month (365.25 / 12), used for daily rate math.</summary>
    public const decimal DaysPerMonth = DaysPerYear / 12m;

    /// <summary>
    /// Occurrence dates inside <paramref name="rangeStart"/>..<paramref name="rangeEnd"/> inclusive.
    /// One-time items (empty frequency) occur only on <paramref name="startDate"/>.
    /// This is the same walk <c>ProjectionService</c> uses.
    /// </summary>
    public static List<DateTime> OccurrenceDates(
        DateTime startDate,
        DateTime? endDate,
        string? frequency,
        int? interval,
        DateTime rangeStart,
        DateTime rangeEnd)
    {
        var dates = new List<DateTime>();

        if (string.IsNullOrWhiteSpace(frequency))
        {
            if (startDate >= rangeStart && startDate <= rangeEnd)
            {
                if (!endDate.HasValue || startDate <= endDate.Value)
                    dates.Add(startDate);
            }
            return dates;
        }

        var currentDate = startDate;
        while (currentDate < rangeStart)
            currentDate = NextOccurrence(currentDate, frequency, interval);

        while (currentDate <= rangeEnd)
        {
            if (endDate.HasValue && currentDate > endDate.Value)
                break;

            dates.Add(currentDate);
            currentDate = NextOccurrence(currentDate, frequency, interval);
        }

        return dates;
    }
}
