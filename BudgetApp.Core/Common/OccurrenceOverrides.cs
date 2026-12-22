using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// One expense or income occurrence after its skip or lock is applied. ScheduledDate is the
/// recurrence day and the exception key (SkipDate). PaymentDate is DateOverride when a lock
/// moved the occurrence, otherwise the scheduled day.
/// </summary>
public sealed record ResolvedOccurrence(
    DateTime ScheduledDate,
    DateTime PaymentDate,
    bool IsSkipped,
    bool IsLocked,
    decimal? AmountOverride,
    DateTime? DateOverride)
{
    public bool IsMoved => PaymentDate.Date != ScheduledDate.Date;

    public decimal AmountOr(decimal baseAmount) => AmountOverride ?? baseAmount;
}

/// <summary>
/// Shared by the projection and bank matching so a locked expense or income is read the same way
/// in both. Expense and income exceptions ignore AccountId: each item has one account.
/// </summary>
public static class OccurrenceOverrides
{
    public static bool IsSingleAccountItem(string itemType) =>
        itemType is "Expense" or "Income";

    /// <summary>
    /// Occurrences whose payment day falls in [rangeStart, rangeEnd]. A scheduled day outside the
    /// range is included when a lock moves it in; a scheduled day in the range is dropped when a
    /// lock moves it out. A skipped occurrence is returned with IsSkipped (a skip wins over a lock
    /// on the same day) so callers decide whether to drop it.
    /// </summary>
    public static List<ResolvedOccurrence> Resolve(
        string itemType,
        int itemId,
        DateTime startDate,
        DateTime? endDate,
        string? frequency,
        int? interval,
        DateTime rangeStart,
        DateTime rangeEnd,
        IEnumerable<RecurringItemException> exceptions)
    {
        var mine = exceptions
            .Where(e => e.IsActive && e.ItemType == itemType && e.ItemId == itemId)
            .ToList();

        var dates = RecurrenceCalculator.OccurrenceDates(startDate, endDate, frequency, interval, rangeStart, rangeEnd);
        foreach (var moved in mine.Where(e => e.DateOverride is DateTime d
                     && d.Date >= rangeStart.Date && d.Date <= rangeEnd.Date))
        {
            var key = moved.SkipDate.Date;
            if (dates.Any(d => d.Date == key))
                continue;
            var match = RecurrenceCalculator
                .OccurrenceDates(startDate, endDate, frequency, interval, key, key.AddDays(1).AddTicks(-1))
                .FirstOrDefault(d => d.Date == key);
            if (match != default)
                dates.Add(match);
        }

        var result = new List<ResolvedOccurrence>();
        foreach (var date in dates.OrderBy(d => d))
        {
            var hits = mine.Where(e => e.SkipDate.Date == date.Date).ToList();
            var inRange = date >= rangeStart && date <= rangeEnd;

            if (hits.Any(e => e.IsSkip))
            {
                if (inRange)
                    result.Add(new ResolvedOccurrence(date, date, true, false, null, null));
                continue;
            }

            var lockRow = hits.FirstOrDefault(e => e.IsLock);
            var payment = lockRow?.DateOverride is DateTime overrideDate
                ? DateTime.SpecifyKind(overrideDate.Date, DateTimeKind.Utc)
                : date;
            if (lockRow?.DateOverride != null
                ? payment.Date < rangeStart.Date || payment.Date > rangeEnd.Date
                : !inRange)
            {
                continue;
            }

            result.Add(new ResolvedOccurrence(
                date,
                payment,
                false,
                lockRow != null,
                lockRow?.AmountOverride,
                lockRow?.DateOverride));
        }

        return result;
    }
}
