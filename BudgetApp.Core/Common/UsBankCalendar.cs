namespace BudgetApp.Core.Common;

/// <summary>
/// US Federal Reserve bank holidays and business days. Pure date math, no clock.
///
/// The eleven holidays are New Year's Day, Martin Luther King Jr. Day, Washington's Birthday, Memorial Day,
/// Juneteenth, Independence Day, Labor Day, Columbus Day, Veterans Day, Thanksgiving Day, and Christmas Day.
/// A fixed-date holiday on a Saturday is observed on the Friday before, and on a Sunday is observed on the
/// Monday after. Because of that, New Year's Day of year Y+1 can be observed on 31 December of year Y, so
/// every lookup for year Y also considers the holidays of Y+1.
/// A business day is Monday through Friday and not an observed holiday.
/// </summary>
public static class UsBankCalendar
{
    public readonly record struct Holiday(string Name, DateTime Date);

    /// <summary>Holidays observed on a date inside <paramref name="year"/>, in date order.</summary>
    public static IReadOnlyList<Holiday> ObservedHolidays(int year)
    {
        var observed = new List<Holiday>();
        observed.AddRange(Candidates(year).Where(h => h.Date.Year == year));
        observed.AddRange(Candidates(year + 1).Where(h => h.Date.Year == year));
        return observed.OrderBy(h => h.Date).ToList();
    }

    public static bool IsBankHoliday(DateTime date)
    {
        var day = date.Date;
        return ObservedHolidays(day.Year).Any(h => h.Date == day);
    }

    public static bool IsBusinessDay(DateTime date)
    {
        var day = date.Date;
        return day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !IsBankHoliday(day);
    }

    /// <summary>The date itself when it is a business day, otherwise the next business day after it.</summary>
    public static DateTime OnOrAfterBusinessDay(DateTime date)
    {
        var day = date.Date;
        while (!IsBusinessDay(day))
            day = day.AddDays(1);
        return day;
    }

    /// <summary>Every holiday of <paramref name="year"/> on its observed date. That date can fall in year - 1.</summary>
    private static IEnumerable<Holiday> Candidates(int year)
    {
        yield return new Holiday("New Year's Day", Observed(new DateTime(year, 1, 1)));
        yield return new Holiday("Martin Luther King Jr. Day", NthWeekday(year, 1, DayOfWeek.Monday, 3));
        yield return new Holiday("Washington's Birthday", NthWeekday(year, 2, DayOfWeek.Monday, 3));
        yield return new Holiday("Memorial Day", LastWeekday(year, 5, DayOfWeek.Monday));
        yield return new Holiday("Juneteenth", Observed(new DateTime(year, 6, 19)));
        yield return new Holiday("Independence Day", Observed(new DateTime(year, 7, 4)));
        yield return new Holiday("Labor Day", NthWeekday(year, 9, DayOfWeek.Monday, 1));
        yield return new Holiday("Columbus Day", NthWeekday(year, 10, DayOfWeek.Monday, 2));
        yield return new Holiday("Veterans Day", Observed(new DateTime(year, 11, 11)));
        yield return new Holiday("Thanksgiving Day", NthWeekday(year, 11, DayOfWeek.Thursday, 4));
        yield return new Holiday("Christmas Day", Observed(new DateTime(year, 12, 25)));
    }

    private static DateTime Observed(DateTime fixedDate) => fixedDate.DayOfWeek switch
    {
        DayOfWeek.Saturday => fixedDate.AddDays(-1),
        DayOfWeek.Sunday => fixedDate.AddDays(1),
        _ => fixedDate
    };

    private static DateTime NthWeekday(int year, int month, DayOfWeek weekday, int n)
    {
        var first = new DateTime(year, month, 1);
        var offset = ((int)weekday - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + 7 * (n - 1));
    }

    private static DateTime LastWeekday(int year, int month, DayOfWeek weekday)
    {
        var last = new DateTime(year, month, DateTime.DaysInMonth(year, month));
        var offset = ((int)last.DayOfWeek - (int)weekday + 7) % 7;
        return last.AddDays(-offset);
    }
}
