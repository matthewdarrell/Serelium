using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Unit tests for RecurrenceCalculator (the single source of truth for frequency math)
/// and the interval-aware CalculateNextDueDate on recurring entities.
/// </summary>
public class RecurrenceCalculatorTests
{
    private static readonly DateTime Base = new(2026, 1, 1);

    #region NextOccurrence — base units (interval 1)

    [Theory]
    [InlineData("daily", 1)]
    [InlineData("weekly", 7)]
    [InlineData("biweekly", 14)]
    public void NextOccurrence_DayBasedUnits_AdvancesByDays(string frequency, int expectedDays)
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, frequency, null);
        Assert.Equal(Base.AddDays(expectedDays), next);
    }

    [Theory]
    [InlineData("monthly", 1)]
    [InlineData("quarterly", 3)]
    [InlineData("semiannually", 6)]
    public void NextOccurrence_MonthBasedUnits_AdvancesByMonths(string frequency, int expectedMonths)
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, frequency, null);
        Assert.Equal(Base.AddMonths(expectedMonths), next);
    }

    [Theory]
    [InlineData("yearly")]
    [InlineData("annually")]
    [InlineData("YEARLY")] // case-insensitive
    public void NextOccurrence_YearlyUnits_AdvancesOneYear(string frequency)
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, frequency, null);
        Assert.Equal(Base.AddYears(1), next);
    }

    [Fact]
    public void NextOccurrence_UnknownFrequency_DefaultsToMonthly()
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, "gibberish", null);
        Assert.Equal(Base.AddMonths(1), next);
    }

    #endregion

    #region NextOccurrence — interval multiplier

    [Fact]
    public void NextOccurrence_EveryThreeWeeks_Advances21Days()
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, "Weekly", 3);
        Assert.Equal(Base.AddDays(21), next);
    }

    [Fact]
    public void NextOccurrence_EveryTwoMonths_Advances2Months()
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, "Monthly", 2);
        Assert.Equal(Base.AddMonths(2), next);
    }

    [Theory]
    [InlineData(null, 7)]  // null -> 1
    [InlineData(0, 7)]     // non-positive -> 1
    [InlineData(-5, 7)]    // negative -> 1
    [InlineData(1, 7)]
    [InlineData(2, 14)]
    public void NextOccurrence_NormalizesNonPositiveIntervalToOne(int? interval, int expectedDays)
    {
        var next = RecurrenceCalculator.NextOccurrence(Base, "Weekly", interval);
        Assert.Equal(Base.AddDays(expectedDays), next);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(0, 1)]
    [InlineData(3, 3)]
    public void NormalizeInterval_ClampsToPositive(int? input, int expected)
    {
        Assert.Equal(expected, RecurrenceCalculator.NormalizeInterval(input));
    }

    #endregion

    #region NormalizeToMonthly

    [Theory]
    [InlineData(100, "Monthly", null, 100)]
    [InlineData(100, "Weekly", null, 433.33)]     // 100 * 52 / 12
    [InlineData(100, "Biweekly", null, 216.67)]   // 100 * 26 / 12
    [InlineData(300, "Quarterly", null, 100)]     // 300 / 3
    [InlineData(1200, "Yearly", null, 100)]       // 1200 / 12
    [InlineData(100, "Monthly", 2, 50)]           // every 2 months -> half
    [InlineData(100, "Weekly", 3, 144.44)]        // every 3 weeks -> 433.33 / 3
    public void NormalizeToMonthly_IsIntervalAware(double amount, string frequency, int? interval, double expected)
    {
        var result = RecurrenceCalculator.NormalizeToMonthly((decimal)amount, frequency, interval);
        Assert.Equal((decimal)expected, Math.Round(result, 2));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Unknown")]
    public void NormalizeToMonthly_OneTimeOrUnknown_ReturnsAmountUnchanged(string? frequency)
    {
        var result = RecurrenceCalculator.NormalizeToMonthly(100m, frequency, 5);
        Assert.Equal(100m, result);
    }

    [Theory]
    [InlineData(100, "Monthly", null, 100)]
    [InlineData(27.08, "Yearly", null, 324.96)]
    [InlineData(100, "Quarterly", null, 300)]
    [InlineData(433.33, "Weekly", null, 100)]
    public void AmountFromMonthly_InvertsNormalizeToMonthly(double monthly, string frequency, int? interval, double expected)
    {
        var result = RecurrenceCalculator.AmountFromMonthly((decimal)monthly, frequency, interval);
        Assert.Equal((decimal)expected, Math.Round(result, 2));
    }

    [Fact]
    public void PeriodDays_YearlyExceedsANinetyDayLookback()
    {
        Assert.True(RecurrenceCalculator.PeriodDays("Yearly", null) > 90);
        Assert.True(RecurrenceCalculator.PeriodDays("Quarterly", null) > 90);
        Assert.True(RecurrenceCalculator.PeriodDays("Monthly", null) < 90);
    }

    #endregion

    #region Entity CalculateNextDueDate — interval-aware

    [Fact]
    public void ExpenseNextDueDate_EveryThreeWeeks_LandsOn21DayBoundary()
    {
        // Start 2 weeks ago; with a 3-week cadence the next due date is start + 3 weeks (in the future)
        var start = DateTime.Today.AddDays(-14);
        var expense = new Expense { StartDate = start, Frequency = "Weekly", FrequencyInterval = 3 };

        var next = expense.CalculateNextDueDate();

        Assert.Equal(start.AddDays(21), next);
        Assert.True(next > DateTime.Today);
    }

    [Fact]
    public void IncomeNextDueDate_EveryTwoWeeks_StaysOnCadence()
    {
        var start = DateTime.Today.AddDays(-1);
        var income = new Income { StartDate = start, Frequency = "Weekly", FrequencyInterval = 2 };

        var next = income.CalculateNextDueDate();

        Assert.Equal(start.AddDays(14), next);
    }

    [Fact]
    public void TransferNextDueDate_IntervalRespectsEndDate()
    {
        var start = DateTime.Today.AddDays(-10);
        var transfer = new Transfer
        {
            StartDate = start,
            Frequency = "Weekly",
            FrequencyInterval = 3,
            EndDate = DateTime.Today.AddDays(5) // next occurrence (start+21) is past EndDate
        };

        var next = transfer.CalculateNextDueDate();

        Assert.Equal(DateTime.MaxValue, next);
    }

    #endregion

    #region NormalizeToDaily (pantry consumption rates)

    [Theory]
    [InlineData(7, "Weekly", null, 1.0)]        // 7 protein shakes a week is exactly 1/day
    [InlineData(6, "Weekly", null, 6.0 / 7)]    // the real-world "5-7 days a week" case
    [InlineData(2, "Daily", null, 2.0)]         // 2 Pepsi Zero a day
    [InlineData(1, "Biweekly", null, 1.0 / 14)]
    [InlineData(1, "Weekly", 2, 1.0 / 14)]      // interval multiplies the base unit
    [InlineData(3, "Daily", 3, 1.0)]            // 3 every 3 days
    public void NormalizeToDaily_ConvertsFrequencyToDailyRate(
        double amount, string frequency, int? interval, double expected)
    {
        var result = RecurrenceCalculator.NormalizeToDaily((decimal)amount, frequency, interval);

        Assert.Equal((decimal)expected, result, precision: 10);
    }

    [Fact]
    public void NormalizeToDaily_UsesCalendarAveragesForMonthlyAndYearly()
    {
        // 30.4375 days/month and 365.25 days/year keep long-horizon projections from drifting
        Assert.Equal(1m / RecurrenceCalculator.DaysPerMonth,
            RecurrenceCalculator.NormalizeToDaily(1m, "Monthly", null), precision: 10);
        Assert.Equal(1m / RecurrenceCalculator.DaysPerYear,
            RecurrenceCalculator.NormalizeToDaily(1m, "Yearly", null), precision: 10);
        Assert.Equal(1m / (3m * RecurrenceCalculator.DaysPerMonth),
            RecurrenceCalculator.NormalizeToDaily(1m, "Quarterly", null), precision: 10);
        Assert.Equal(1m / (6m * RecurrenceCalculator.DaysPerMonth),
            RecurrenceCalculator.NormalizeToDaily(1m, "Semiannually", null), precision: 10);
    }

    [Fact]
    public void NormalizeToDaily_WithSevenPerWeek_IsExactlyOneNotAnApproximation()
    {
        // Routing through NormalizeToMonthly (52 weeks = 364 days) and dividing again would give
        // 0.9966, which is invisible in a budget total but shifts a run-out date by a day.
        Assert.Equal(1m, RecurrenceCalculator.NormalizeToDaily(7m, "Weekly", null));
    }

    [Fact]
    public void NormalizeToDaily_WithUnknownFrequency_TreatsAmountAsDaily()
    {
        Assert.Equal(3m, RecurrenceCalculator.NormalizeToDaily(3m, "", null));
        Assert.Equal(3m, RecurrenceCalculator.NormalizeToDaily(3m, null, null));
        Assert.Equal(3m, RecurrenceCalculator.NormalizeToDaily(3m, "Fortnightly", null));
    }

    [Fact]
    public void NormalizeToDaily_WithNonPositiveInterval_TreatsItAsOne()
    {
        Assert.Equal(1m, RecurrenceCalculator.NormalizeToDaily(7m, "Weekly", 0));
        Assert.Equal(1m, RecurrenceCalculator.NormalizeToDaily(7m, "Weekly", -3));
    }

    [Fact]
    public void NormalizeToDaily_IsCaseAndWhitespaceInsensitive()
    {
        Assert.Equal(1m, RecurrenceCalculator.NormalizeToDaily(7m, "  WEEKLY  ", null));
    }

    #endregion
}
