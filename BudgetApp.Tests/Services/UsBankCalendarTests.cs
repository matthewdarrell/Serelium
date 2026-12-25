using BudgetApp.Core.Common;
using Xunit;

namespace BudgetApp.Tests.Services;

public class UsBankCalendarTests
{
    private static DateTime[] Dates(int year) =>
        UsBankCalendar.ObservedHolidays(year).Select(h => h.Date).ToArray();

    [Fact]
    public void Holidays2028_AreTheElevenFederalReserveHolidays_WithObservedRules()
    {
        // 2028: Jan 1 is a Saturday (observed Fri 2027-12-31, so it is a 2027 holiday), Jun 19 Mon,
        // Jul 4 Tue, Nov 11 Sat (observed Fri Nov 10), Dec 25 Mon.
        var expected = new[]
        {
            new DateTime(2028, 1, 17),   // Martin Luther King Jr. Day, 3rd Monday
            new DateTime(2028, 2, 21),   // Washington's Birthday, 3rd Monday
            new DateTime(2028, 5, 29),   // Memorial Day, last Monday
            new DateTime(2028, 6, 19),   // Juneteenth
            new DateTime(2028, 7, 4),    // Independence Day
            new DateTime(2028, 9, 4),    // Labor Day, 1st Monday
            new DateTime(2028, 10, 9),   // Columbus Day, 2nd Monday
            new DateTime(2028, 11, 10),  // Veterans Day (Saturday Nov 11 observed Friday)
            new DateTime(2028, 11, 23),  // Thanksgiving, 4th Thursday
            new DateTime(2028, 12, 25)   // Christmas
        };

        Assert.Equal(expected, Dates(2028));
        Assert.Equal(
            ["Martin Luther King Jr. Day", "Washington's Birthday", "Memorial Day", "Juneteenth", "Independence Day",
             "Labor Day", "Columbus Day", "Veterans Day", "Thanksgiving Day", "Christmas Day"],
            UsBankCalendar.ObservedHolidays(2028).Select(h => h.Name).ToArray());
    }

    [Fact]
    public void NewYearsDayOnSaturday_IsObservedOnDecember31OfThePreviousYear()
    {
        // 2028-01-01 is a Saturday, so the holiday lands on Friday 2027-12-31.
        Assert.Equal(DayOfWeek.Saturday, new DateTime(2028, 1, 1).DayOfWeek);
        Assert.Contains(new DateTime(2027, 12, 31), Dates(2027));
        Assert.DoesNotContain(new DateTime(2028, 1, 1), Dates(2028));
        Assert.True(UsBankCalendar.IsBankHoliday(new DateTime(2027, 12, 31)));
        Assert.False(UsBankCalendar.IsBusinessDay(new DateTime(2027, 12, 31)));
        Assert.Equal(new DateTime(2028, 1, 3), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2027, 12, 31)));
        // 2027 observes its own eleven holidays plus 2028's New Year's Day.
        Assert.Equal(12, Dates(2027).Length);
    }

    [Fact]
    public void FixedHolidayOnSunday_IsObservedOnMonday_AndOnSaturdayOnFriday()
    {
        // 2027: Jun 19 is Saturday -> Fri Jun 18; Jul 4 is Sunday -> Mon Jul 5; Dec 25 is Saturday -> Fri Dec 24.
        Assert.Equal(DayOfWeek.Saturday, new DateTime(2027, 6, 19).DayOfWeek);
        Assert.Equal(DayOfWeek.Sunday, new DateTime(2027, 7, 4).DayOfWeek);
        var holidays2027 = Dates(2027);
        Assert.Contains(new DateTime(2027, 6, 18), holidays2027);
        Assert.Contains(new DateTime(2027, 7, 5), holidays2027);
        Assert.Contains(new DateTime(2027, 12, 24), holidays2027);
        Assert.DoesNotContain(new DateTime(2027, 7, 4), holidays2027);

        // 2023: Jan 1 is a Sunday -> Mon Jan 2; Nov 11 is a Saturday -> Fri Nov 10.
        Assert.Contains(new DateTime(2023, 1, 2), Dates(2023));
        Assert.Contains(new DateTime(2023, 11, 10), Dates(2023));
    }

    [Theory]
    [InlineData(2026, 1, 19)]
    [InlineData(2026, 2, 16)]
    [InlineData(2026, 5, 25)]
    [InlineData(2026, 9, 7)]
    [InlineData(2026, 10, 12)]
    [InlineData(2026, 11, 26)]
    [InlineData(2026, 12, 25)]
    [InlineData(2025, 5, 26)]
    [InlineData(2025, 11, 27)]
    public void FloatingHolidays_LandOnTheirOrdinalWeekday(int year, int month, int day)
    {
        Assert.Contains(new DateTime(year, month, day), Dates(year));
    }

    [Fact]
    public void EveryYear_HasElevenObservedHolidaysCountingTheNextYearsDecember31()
    {
        for (var year = 2020; year <= 2040; year++)
        {
            var count = Dates(year).Length;
            var newYearsObservedBack = new DateTime(year + 1, 1, 1).DayOfWeek == DayOfWeek.Saturday;
            var thisYearsNewYearsObservedBack = new DateTime(year, 1, 1).DayOfWeek == DayOfWeek.Saturday;
            var expected = 11 - (thisYearsNewYearsObservedBack ? 1 : 0) + (newYearsObservedBack ? 1 : 0);
            Assert.Equal(expected, count);
            Assert.All(Dates(year), d => Assert.Equal(year, d.Year));
        }
    }

    [Fact]
    public void ThanksgivingFriday_AndSaturdayChristmasEve_AreBusinessDayRules()
    {
        // 2028-11-23 (Thanksgiving) -> Friday 2028-11-24.
        Assert.Equal(new DateTime(2028, 11, 24), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2028, 11, 23)));
        // 2028-12-23 is a Saturday. Sunday is closed and Monday 12-25 is Christmas, so Tuesday 12-26.
        Assert.Equal(DayOfWeek.Saturday, new DateTime(2028, 12, 23).DayOfWeek);
        Assert.Equal(new DateTime(2028, 12, 26), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2028, 12, 23)));
        Assert.Equal(new DateTime(2028, 12, 26), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2028, 12, 24)));
        Assert.Equal(new DateTime(2028, 12, 26), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2028, 12, 25)));
    }

    [Fact]
    public void OnOrAfterBusinessDay_LeavesBusinessDaysAlone_AndDropsTheTimeOfDay()
    {
        var wednesday = new DateTime(2026, 12, 23, 15, 30, 0, DateTimeKind.Utc);
        Assert.True(UsBankCalendar.IsBusinessDay(wednesday));
        Assert.Equal(new DateTime(2026, 12, 23), UsBankCalendar.OnOrAfterBusinessDay(wednesday));
        Assert.False(UsBankCalendar.IsBankHoliday(wednesday));

        // 2027-01-23 Saturday -> Monday 01-25 (MLK Day 2027 is Jan 18, so it does not interfere).
        Assert.Equal(new DateTime(2027, 1, 25), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2027, 1, 23)));
        // Friday before a Monday holiday weekend stays put; the Saturday before MLK Day moves to Tuesday.
        Assert.Equal(new DateTime(2028, 1, 14), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2028, 1, 14)));
        Assert.Equal(new DateTime(2028, 1, 18), UsBankCalendar.OnOrAfterBusinessDay(new DateTime(2028, 1, 15)));
    }
}
