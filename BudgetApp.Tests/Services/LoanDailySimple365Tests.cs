using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// DailySimple365 is daily simple interest on a fixed 365-day year. DailySimple stays actual/actual
/// and Monthly stays APR/12. The Loan #40 figures are a 60-month SoFi-style personal loan whose
/// lender does not count 29 February differently.
/// </summary>
public class LoanDailySimple365Tests
{
    private const decimal Loan40Principal = 49000m;
    private const decimal Loan40Payment = 962.23m;
    private const decimal Loan40Apr = 6.65m;
    private const int Loan40PaymentDay = 23;
    private static readonly DateTime Loan40Start = new(2026, 12, 23);
    private static readonly DateTime Loan40First = new(2027, 1, 23);
    private static readonly DateTime Loan40Maturity = new(2031, 12, 23);
    private static readonly DateTime Loan40AsOf = new(2026, 12, 25);

    private static LoanAmortizationResult Loan40FromStoredAccrual(string? method) =>
        LoanAmortizationCalculator.Calculate(
            Loan40Principal, Loan40Payment, Loan40Apr, Loan40PaymentDay, Loan40AsOf,
            interestMethod: method,
            accruedInterest: 17.85m,
            balanceAsOfDate: Loan40AsOf,
            maturityDate: Loan40Maturity,
            firstPaymentDate: Loan40First);

    private static LoanHistorySchedule Loan40FromOrigination(string? method) =>
        LoanAmortizationCalculator.BuildHistory(
            Loan40Principal, Loan40Payment, Loan40Apr, Loan40PaymentDay, Loan40AsOf,
            Loan40Principal, Loan40Start, method,
            firstPaymentDate: Loan40First,
            maturityDate: Loan40Maturity);

    [Fact]
    public void InterestMethods_AcceptThreeNames_CanonicalizeCase_AndRejectTheRest()
    {
        Assert.True(LoanInterestMethods.IsAllowed(null));
        Assert.True(LoanInterestMethods.IsAllowed(" "));
        Assert.True(LoanInterestMethods.IsAllowed("monthly"));
        Assert.True(LoanInterestMethods.IsAllowed("DailySimple"));
        Assert.True(LoanInterestMethods.IsAllowed(" dailysimple365 "));
        Assert.False(LoanInterestMethods.IsAllowed("Daily365"));
        Assert.False(LoanInterestMethods.IsAllowed("DailySimple366"));

        Assert.Equal("DailySimple365", LoanInterestMethods.Canonical(" dailysimple365 "));
        Assert.Equal("DailySimple", LoanInterestMethods.Canonical("DAILYSIMPLE"));
        Assert.Equal("Monthly", LoanInterestMethods.Canonical("monthly"));
        Assert.Null(LoanInterestMethods.Canonical("  "));
        Assert.Equal("Compound", LoanInterestMethods.Canonical(" Compound "));

        Assert.True(LoanInterestMethods.IsDailySimple("DailySimple"));
        Assert.False(LoanInterestMethods.IsDailySimple("DailySimple365"));
        Assert.True(LoanInterestMethods.IsDailySimple365("DailySimple365"));
        Assert.False(LoanInterestMethods.IsDailySimple365("DailySimple"));
        Assert.True(LoanInterestMethods.IsDaily("DailySimple"));
        Assert.True(LoanInterestMethods.IsDaily("DailySimple365"));
        Assert.False(LoanInterestMethods.IsDaily("Monthly"));
        Assert.False(LoanInterestMethods.IsDaily(null));

        Assert.Null(LoanAmortizationCalculator.ValidateAccrual(null, "DailySimple365", null));
        Assert.Equal(
            "Interest method must be Monthly, DailySimple, DailySimple365, or DailySimpleBusinessDay.",
            LoanAmortizationCalculator.ValidateAccrual(null, "Compound", null));
    }

    [Fact]
    public void DayCountFraction_Fixed365CountsEveryDayAs1Over365_ActualActualStillSplitsTheYear()
    {
        var decToJan = new DateTime(2027, 12, 5);
        var janFifth = new DateTime(2028, 1, 5);
        Assert.Equal(31m / 365m, LoanAmortizationCalculator.Actual365Fraction(decToJan, janFifth));
        Assert.Equal(
            31m / 365m,
            LoanAmortizationCalculator.DayCountFraction(decToJan, janFifth, LoanInterestMethods.DailySimple365));

        var leapFebruary = LoanAmortizationCalculator.DayCountFraction(
            new DateTime(2028, 2, 5), new DateTime(2028, 3, 5), LoanInterestMethods.DailySimple365);
        Assert.Equal(29m / 365m, leapFebruary);

        var wholeLeapYear = LoanAmortizationCalculator.DayCountFraction(
            new DateTime(2028, 1, 1), new DateTime(2029, 1, 1), LoanInterestMethods.DailySimple365);
        Assert.Equal(366m / 365m, wholeLeapYear);

        var actualActual = LoanAmortizationCalculator.DayCountFraction(
            new DateTime(2028, 2, 5), new DateTime(2028, 3, 5), LoanInterestMethods.DailySimple);
        Assert.Equal(29m / 366m, actualActual);
        Assert.Equal(
            LoanAmortizationCalculator.ActualActualFraction(decToJan, janFifth),
            LoanAmortizationCalculator.DayCountFraction(decToJan, janFifth, LoanInterestMethods.DailySimple));

        foreach (var method in new string?[] { null, LoanInterestMethods.Monthly })
        {
            Assert.Equal(
                29m / 366m,
                LoanAmortizationCalculator.DayCountFraction(new DateTime(2028, 2, 5), new DateTime(2028, 3, 5), method));
        }

        Assert.Equal(0m, LoanAmortizationCalculator.Actual365Fraction(janFifth, janFifth));
        Assert.Equal(0m, LoanAmortizationCalculator.Actual365Fraction(janFifth, decToJan));
        Assert.Equal(
            0m,
            LoanAmortizationCalculator.DayCountFraction(janFifth, decToJan, LoanInterestMethods.DailySimple365));
    }

    [Fact]
    public void Loan40_StoredAccrual_FixedYearAddsLeapYearInterestAndLandsTheLastPaymentAbove()
    {
        var fixed365 = Loan40FromStoredAccrual(LoanInterestMethods.DailySimple365);
        var actualActual = Loan40FromStoredAccrual(LoanInterestMethods.DailySimple);

        Assert.True(fixed365.PaysOff);
        Assert.True(actualActual.PaysOff);
        Assert.Equal(60, fixed365.Payments.Count);
        Assert.Equal(60, actualActual.Payments.Count);
        Assert.Equal(Loan40First, fixed365.Payments[0].PaymentDate);
        Assert.Equal(Loan40Maturity, fixed365.Payments[^1].PaymentDate);

        Assert.Equal(276.74m, fixed365.Payments[0].InterestPortion);
        Assert.Equal(276.74m, actualActual.Payments[0].InterestPortion);

        Assert.Equal(new DateTime(2028, 1, 23), fixed365.Payments[12].PaymentDate);
        Assert.Equal(228.48m, fixed365.Payments[12].InterestPortion);
        Assert.Equal(228.04m, actualActual.Payments[12].InterestPortion);
        Assert.Equal(224.34m, fixed365.Payments[13].InterestPortion);
        Assert.Equal(223.72m, actualActual.Payments[13].InterestPortion);

        Assert.Equal(965.74m, fixed365.Payments[^1].PaymentAmount);
        Assert.Equal(0m, fixed365.Payments[^1].RemainingBalance);
        Assert.Equal(8737.31m, fixed365.TotalInterest);
        Assert.Equal(57737.31m, fixed365.TotalPaid);

        Assert.Equal(957.43m, actualActual.Payments[^1].PaymentAmount);
        Assert.Equal(8729.00m, actualActual.TotalInterest);
        Assert.Equal(57729.00m, actualActual.TotalPaid);
    }

    [Fact]
    public void Loan40_FromTheOriginalTerms_FixedYearGives965_75AndTotalInterest8737_32()
    {
        var fixed365 = Loan40FromOrigination(LoanInterestMethods.DailySimple365);
        var actualActual = Loan40FromOrigination(LoanInterestMethods.DailySimple);

        Assert.Empty(fixed365.PastPayments);
        Assert.Equal(60, fixed365.Remaining.Payments.Count);
        Assert.Equal(276.75m, fixed365.Remaining.Payments[0].InterestPortion);

        var rows = fixed365.Remaining.Payments;
        var leapRows = rows.Where(row => row.PaymentDate >= new DateTime(2028, 1, 23) && row.PaymentDate <= new DateTime(2029, 1, 23)).ToList();
        Assert.Equal(13, leapRows.Count);
        Assert.Equal(225.14m, rows[11].InterestPortion);
        Assert.Equal(actualActual.Remaining.Payments[11].InterestPortion, rows[11].InterestPortion);

        // Each 2028 row uses days / 365, so it is higher than the actual/actual row.
        Assert.Equal(228.48m, rows[12].InterestPortion);
        Assert.Equal(224.34m, rows[13].InterestPortion);
        Assert.Equal(205.97m, rows[14].InterestPortion);
        Assert.Equal(183.51m, actualActual.Remaining.Payments[21].InterestPortion);
        Assert.Equal(184.04m, rows[21].InterestPortion);
        Assert.All(
            leapRows.Take(12),
            row => Assert.True(
                row.InterestPortion > actualActual.Remaining.Payments[row.PaymentNumber - 1].InterestPortion));

        Assert.Equal(965.75m, rows[^1].PaymentAmount);
        Assert.Equal(8737.32m, fixed365.Remaining.TotalInterest);
        Assert.Equal(8737.32m, fixed365.TotalLifetimeInterest);

        Assert.Equal(957.44m, actualActual.Remaining.Payments[^1].PaymentAmount);
        Assert.Equal(8729.01m, actualActual.Remaining.TotalInterest);
    }

    [Fact]
    public void DailySimple_CalibratedTwelveFortyLoan_IsUnchanged_AndFixed365IsADifferentSchedule()
    {
        var start = new DateTime(2024, 6, 3);
        var maturity = new DateTime(2029, 6, 5);
        var asOf = new DateTime(2026, 12, 15);

        var actualActual = LoanAmortizationCalculator.BuildHistory(
            27682.06m, 1078.33m, 12.40m, 5, asOf, 48000m, start,
            LoanInterestMethods.DailySimple, 94.04m, asOf,
            maturityDate: maturity);
        Assert.Equal(30, actualActual.PastPayments.Count);
        Assert.Equal(27682.06m, actualActual.OriginalScheduleExpectedPrincipal);
        Assert.Equal(0m, actualActual.Difference);
        Assert.Equal(520.39m, actualActual.PastPayments[0].InterestPortion);
        Assert.Equal(291.53m, actualActual.Remaining.Payments[0].InterestPortion);
        Assert.Equal(1060.83m, actualActual.Remaining.Payments[^1].PaymentAmount);
        Assert.Equal(4650.34m, actualActual.Remaining.TotalInterest);

        var fixed365 = LoanAmortizationCalculator.BuildHistory(
            27682.06m, 1078.33m, 12.40m, 5, asOf, 48000m, start,
            LoanInterestMethods.DailySimple365, 94.04m, asOf,
            maturityDate: maturity);
        Assert.Equal(27693.95m, fixed365.OriginalScheduleExpectedPrincipal);
        Assert.NotEqual(actualActual.PastPayments[0].InterestPortion, fixed365.PastPayments[0].InterestPortion);
        Assert.Equal(521.82m, fixed365.PastPayments[0].InterestPortion);

        var warnings = LoanAmortizationCalculator.BuildWarnings(
            27682.06m, 1078.33m, 12.40m, 5, 4, 48000m, start, asOf,
            interestMethod: LoanInterestMethods.DailySimple, accruedInterest: 94.04m, balanceAsOfDate: asOf,
            maturityDate: maturity);
        Assert.DoesNotContain(warnings, warning => warning.Code == LoanWarningCodes.BalanceDrift);
    }

    [Fact]
    public void Monthly_IgnoresTheDayCount_AndStaysAprOverTwelve()
    {
        var monthly = Loan40FromStoredAccrual(LoanInterestMethods.Monthly);
        var unset = Loan40FromStoredAccrual(null);

        Assert.Equal(Math.Round(49000m * 0.0665m / 12m, 2, MidpointRounding.AwayFromZero), monthly.Payments[0].InterestPortion);
        Assert.Equal(959.25m, monthly.Payments[^1].PaymentAmount);
        Assert.Equal(8730.82m, monthly.TotalInterest);
        Assert.Equal(monthly.TotalInterest, unset.TotalInterest);
    }

    [Fact]
    public void DescribeAccrual_Fixed365_CountsDaysOver365_OnTheLeapDayAndAcrossJanuaryFirst()
    {
        var asOf = new DateTime(2028, 2, 20);
        var fixed365 = LoanAmortizationCalculator.DescribeAccrual(
            10000m, 12m, 5, asOf, LoanInterestMethods.DailySimple365, null, null);
        Assert.Equal(49.32m, fixed365.AccruedInterest);
        Assert.True(fixed365.AccruedInterestEstimated);
        Assert.Equal(10049.32m, fixed365.PayoffBalance);
        Assert.Equal("DailySimple365", fixed365.InterestMethod);

        var actualActual = LoanAmortizationCalculator.DescribeAccrual(
            10000m, 12m, 5, asOf, LoanInterestMethods.DailySimple, null, null);
        Assert.Equal(49.18m, actualActual.AccruedInterest);

        var january = new DateTime(2028, 1, 10);
        var crossing = LoanAmortizationCalculator.DescribeAccrual(
            10000m, 12m, 5, january, " dailysimple365 ", null, null,
            startDate: new DateTime(2027, 12, 20), firstPaymentDate: new DateTime(2028, 1, 20));
        Assert.Equal(69.04m, crossing.AccruedInterest);
        Assert.Equal("DailySimple365", crossing.InterestMethod);
        var crossingActual = LoanAmortizationCalculator.DescribeAccrual(
            10000m, 12m, 5, january, LoanInterestMethods.DailySimple, null, null,
            startDate: new DateTime(2027, 12, 20), firstPaymentDate: new DateTime(2028, 1, 20));
        Assert.Equal(68.96m, crossingActual.AccruedInterest);

        var stored = LoanAmortizationCalculator.DescribeAccrual(
            10000m, 12m, 5, asOf, LoanInterestMethods.DailySimple365, 17.85m, new DateTime(2028, 2, 1));
        Assert.False(stored.AccruedInterestEstimated);
        Assert.Equal(17.85m, stored.AccruedInterest);
    }

    [Fact]
    public void PrincipalFromPayoff_Fixed365_UsesDaysOver365_AndOtherMethodsKeepActualActual()
    {
        var asOf = new DateTime(2028, 2, 20);

        var fixed365 = LoanAmortizationCalculator.PrincipalFromPayoff(
            10000m, 12m, 5, asOf, interestMethod: LoanInterestMethods.DailySimple365);
        Assert.Equal((9950.93m, 49.07m), fixed365);

        var actualActual = LoanAmortizationCalculator.PrincipalFromPayoff(
            10000m, 12m, 5, asOf, interestMethod: LoanInterestMethods.DailySimple);
        Assert.Equal((9951.06m, 48.94m), actualActual);

        Assert.Equal(actualActual, LoanAmortizationCalculator.PrincipalFromPayoff(10000m, 12m, 5, asOf));
        Assert.Equal(
            actualActual,
            LoanAmortizationCalculator.PrincipalFromPayoff(10000m, 12m, 5, asOf, interestMethod: LoanInterestMethods.Monthly));

        var crossing = LoanAmortizationCalculator.PrincipalFromPayoff(
            10000m, 12m, 5, new DateTime(2028, 1, 10),
            new DateTime(2027, 12, 20), new DateTime(2028, 1, 20),
            LoanInterestMethods.DailySimple365);
        Assert.Equal((9931.43m, 68.57m), crossing);

        Assert.Equal((500m, 0m), LoanAmortizationCalculator.PrincipalFromPayoff(
            500m, 0m, 5, asOf, interestMethod: LoanInterestMethods.DailySimple365));
    }

    [Fact]
    public void PayoffBackOut_ThenEstimatedAccrual_AgreeWithTheScheduleForFixed365()
    {
        var asOf = new DateTime(2028, 2, 20);
        var (principal, accrued) = LoanAmortizationCalculator.PrincipalFromPayoff(
            10000m, 12m, 5, asOf, interestMethod: LoanInterestMethods.DailySimple365);
        var estimated = LoanAmortizationCalculator.DescribeAccrual(
            principal, 12m, 5, asOf, LoanInterestMethods.DailySimple365, null, null);

        Assert.Equal(accrued, estimated.AccruedInterest, 2);
        Assert.Equal(10000m, estimated.PayoffBalance, 2);

        var schedule = LoanAmortizationCalculator.Calculate(
            principal, 500m, 12m, 5, asOf,
            interestMethod: LoanInterestMethods.DailySimple365,
            accruedInterest: accrued,
            balanceAsOfDate: asOf);
        var next = schedule.Payments[0];
        Assert.Equal(new DateTime(2028, 3, 5), next.PaymentDate);
        var expected = LoanAmortizationCalculator.RoundCents(accrued + principal * 0.12m * (14m / 365m));
        Assert.Equal(expected, next.InterestPortion);
    }

    [Fact]
    public void PaymentBelowInterest_Fixed365_WarnsAndNeverPaysOff()
    {
        var asOf = new DateTime(2028, 2, 20);
        var result = LoanAmortizationCalculator.Calculate(
            100000m, 10m, 10m, 5, asOf, interestMethod: LoanInterestMethods.DailySimple365);
        Assert.True(result.NeverPaysOff);

        var warnings = LoanAmortizationCalculator.BuildWarnings(
            100000m, 10m, 10m, 5, 1, null, null, asOf,
            interestMethod: LoanInterestMethods.DailySimple365);
        Assert.Contains(warnings, warning => warning.Code == LoanWarningCodes.PaymentDoesNotCoverInterest);
    }
}
