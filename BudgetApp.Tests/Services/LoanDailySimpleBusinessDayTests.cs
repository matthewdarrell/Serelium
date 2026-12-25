using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// DailySimpleBusinessDay is actual/actual daily simple interest on payment dates that move to the next US
/// business day. The SoFi figures are a $49,000 60-month personal loan funded 2026-12-23 with a payment day of
/// the 23rd, cross-checked against an independent day-by-day simulation of the contract.
/// </summary>
public class LoanDailySimpleBusinessDayTests
{
    private const decimal Principal = 49000m;
    private const int PaymentDay = 23;
    private static readonly DateTime Start = new(2026, 12, 23);
    private static readonly DateTime FirstPayment = new(2027, 1, 23);
    private static readonly DateTime Maturity = new(2031, 12, 23);
    private const string BusinessDay = LoanInterestMethods.DailySimpleBusinessDay;

    private static LoanAmortizationResult SoFi(decimal apr, decimal payment, string? method = BusinessDay) =>
        LoanAmortizationCalculator.Calculate(
            Principal, payment, apr, PaymentDay, Start,
            interestMethod: method,
            maturityDate: Maturity,
            firstPaymentDate: FirstPayment,
            accrualStart: Start);

    private static int ShiftedCount(LoanAmortizationResult schedule) =>
        schedule.Payments.Count(p => p.PaymentDate.Day != PaymentDay);

    [Fact]
    public void InterestMethods_AcceptFourNames_AndCanonicalizeTheNewOne()
    {
        Assert.True(LoanInterestMethods.IsAllowed(" dailysimplebusinessday "));
        Assert.Equal("DailySimpleBusinessDay", LoanInterestMethods.Canonical(" DAILYSIMPLEBUSINESSDAY "));
        Assert.True(LoanInterestMethods.IsDailySimpleBusinessDay("DailySimpleBusinessDay"));
        Assert.False(LoanInterestMethods.IsDailySimpleBusinessDay("DailySimple"));
        Assert.True(LoanInterestMethods.IsDaily("DailySimpleBusinessDay"));
        Assert.True(LoanInterestMethods.ShiftsToBusinessDay("DailySimpleBusinessDay"));
        Assert.False(LoanInterestMethods.ShiftsToBusinessDay("DailySimple"));
        Assert.False(LoanInterestMethods.ShiftsToBusinessDay("DailySimple365"));
        Assert.False(LoanInterestMethods.ShiftsToBusinessDay(null));
        Assert.False(LoanInterestMethods.IsDailySimple("DailySimpleBusinessDay"));
        Assert.False(LoanInterestMethods.IsDailySimple365("DailySimpleBusinessDay"));
        Assert.False(LoanInterestMethods.IsAllowed("DailySimpleBusiness"));
        Assert.Equal(
            "Interest method must be Monthly, DailySimple, DailySimple365, or DailySimpleBusinessDay.",
            LoanAmortizationCalculator.ValidateAccrual(null, "Compound", null));
        Assert.Null(LoanAmortizationCalculator.ValidateAccrual(null, "DailySimpleBusinessDay", null));
    }

    [Fact]
    public void InterestMethodColumn_IsWideEnoughForTheLongestMethodName()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var context = new BudgetDbContext(options);
        var property = context.Model
            .FindEntityType(typeof(BudgetApp.Core.Entities.LoanAccount))!
            .FindProperty(nameof(BudgetApp.Core.Entities.LoanAccount.InterestMethod))!;

        Assert.True(property.GetMaxLength() >= LoanInterestMethods.DailySimpleBusinessDay.Length);
    }

    [Fact]
    public void PaymentDateFor_ShiftsOnlyTheBusinessDayMethod()
    {
        var saturday = new DateTime(2027, 1, 23);
        Assert.Equal(new DateTime(2027, 1, 25), LoanAmortizationCalculator.PaymentDateFor(saturday, BusinessDay));
        Assert.Equal(saturday, LoanAmortizationCalculator.PaymentDateFor(saturday, LoanInterestMethods.DailySimple));
        Assert.Equal(saturday, LoanAmortizationCalculator.PaymentDateFor(saturday, LoanInterestMethods.DailySimple365));
        Assert.Equal(saturday, LoanAmortizationCalculator.PaymentDateFor(saturday, null));

        Assert.True(LoanAmortizationCalculator.PaymentIsAhead(saturday, new DateTime(2027, 1, 24), BusinessDay));
        Assert.False(LoanAmortizationCalculator.PaymentIsAhead(saturday, new DateTime(2027, 1, 24), LoanInterestMethods.DailySimple));
        Assert.False(LoanAmortizationCalculator.PaymentIsAhead(saturday, new DateTime(2027, 1, 25), BusinessDay));
    }

    [Fact]
    public void SoFiLoanAt665_TwentyOfSixtyPaymentsShift_AndTheLastPaymentIs96360()
    {
        var schedule = SoFi(6.65m, 962.23m);

        Assert.Equal(60, schedule.Payments.Count);
        Assert.Equal(60, schedule.PaymentCount);
        Assert.Equal(20, ShiftedCount(schedule));
        Assert.Equal(
            [1, 5, 10, 13, 16, 19, 21, 23, 24, 30, 33, 36, 38, 39, 42, 47, 50, 51, 56, 59],
            schedule.Payments.Where(p => p.PaymentDate.Day != PaymentDay).Select(p => p.PaymentNumber).ToArray());

        var first = schedule.Payments[0];
        Assert.Equal(new DateTime(2027, 1, 25), first.PaymentDate);
        Assert.Equal(294.60m, first.InterestPortion);
        Assert.Equal(962.23m, first.PaymentAmount);

        var last = schedule.Payments[^1];
        Assert.Equal(new DateTime(2031, 12, 23), last.PaymentDate);
        Assert.Equal(963.60m, last.PaymentAmount);
        Assert.Equal(962.23m + 1.37m, last.PaymentAmount);
        Assert.Equal(5.06m, last.InterestPortion);
        Assert.Equal(0m, last.RemainingBalance);

        Assert.Equal(8735.17m, schedule.TotalInterest);
        Assert.Equal(57735.17m, schedule.TotalPaid);
        Assert.Equal(new DateTime(2031, 12, 23), schedule.PayoffDate);
        Assert.Equal(new DateTime(2027, 1, 25), schedule.NextPaymentDate);
    }

    [Fact]
    public void SoFiLoanAt665_RowsAroundTheLeapYearMatchTheIndependentSimulation()
    {
        var byNumber = SoFi(6.65m, 962.23m).Payments.ToDictionary(p => p.PaymentNumber);

        // (number, scheduled day, actual date, interest) from a day-by-day Actual/Actual simulation.
        var expected = new (int Number, DateTime Date, decimal Interest)[]
        {
            (2, new DateTime(2027, 2, 23), 255.37m),
            (13, new DateTime(2028, 1, 24), 235.39m),   // Sunday Jan 23 -> Monday
            (14, new DateTime(2028, 2, 23), 216.55m),   // 31 days of 2028 are counted as 1/366
            (15, new DateTime(2028, 3, 23), 205.40m),
            (16, new DateTime(2028, 4, 24), 222.25m),   // Sunday
            (19, new DateTime(2028, 7, 24), 202.58m),   // Sunday
            (21, new DateTime(2028, 9, 25), 206.47m),   // Saturday
            (23, new DateTime(2028, 11, 24), 191.22m),  // Thanksgiving Thursday 11-23 -> Friday
            (24, new DateTime(2028, 12, 26), 186.74m)   // Saturday, Christmas Monday -> Tuesday
        };

        foreach (var (number, date, interest) in expected)
        {
            Assert.Equal(date, byNumber[number].PaymentDate);
            Assert.Equal(interest, byNumber[number].InterestPortion);
        }
    }

    [Fact]
    public void SoFiLoanAt690_LastPaymentIs96968_AndTotalPaidIsWithinTheTilaDisclosure()
    {
        var schedule = SoFi(6.90m, 967.99m);

        Assert.Equal(60, schedule.Payments.Count);
        Assert.Equal(20, ShiftedCount(schedule));
        Assert.Equal(new DateTime(2027, 1, 25), schedule.Payments[0].PaymentDate);
        Assert.Equal(305.68m, schedule.Payments[0].InterestPortion);
        Assert.Equal(969.68m, schedule.Payments[^1].PaymentAmount);
        Assert.Equal(5.29m, schedule.Payments[^1].InterestPortion);
        Assert.Equal(9081.09m, schedule.TotalInterest);
        Assert.Equal(58081.09m, schedule.TotalPaid);

        const decimal tilaTotalOfPayments = 58079.40m;
        Assert.Equal(1.69m, schedule.TotalPaid!.Value - tilaTotalOfPayments);
    }

    [Fact]
    public void SameLoanOnDailySimple_PaysOnTheScheduledDay_AndIsNotChanged()
    {
        var plain = SoFi(6.65m, 962.23m, LoanInterestMethods.DailySimple);

        Assert.Equal(60, plain.Payments.Count);
        Assert.All(plain.Payments, p => Assert.Equal(PaymentDay, p.PaymentDate.Day));
        Assert.Equal(new DateTime(2027, 1, 23), plain.Payments[0].PaymentDate);
        Assert.Equal(new DateTime(2031, 12, 23), plain.Payments[^1].PaymentDate);

        var shifted = SoFi(6.65m, 962.23m);
        Assert.NotEqual(plain.TotalInterest, shifted.TotalInterest);
        Assert.NotEqual(plain.Payments[0].InterestPortion, shifted.Payments[0].InterestPortion);

        // First period on DailySimple stops on Saturday the 23rd: 9 days of 2026 and 22 days of 2027.
        var expectedFirst = LoanAmortizationCalculator.RoundCents(Principal * 0.0665m * (9m / 365m + 22m / 365m));
        Assert.Equal(expectedFirst, plain.Payments[0].InterestPortion);
    }

    [Fact]
    public void DailySimple365AndMonthly_IgnoreWeekendsToo()
    {
        foreach (var method in new[] { LoanInterestMethods.DailySimple365, LoanInterestMethods.Monthly, null })
        {
            var schedule = SoFi(6.65m, 962.23m, method);
            Assert.All(schedule.Payments, p => Assert.Equal(PaymentDay, p.PaymentDate.Day));
        }
    }

    [Fact]
    public void ShiftDoesNotCarryForward_TheNextScheduledDayIsStillThe23rd()
    {
        var schedule = SoFi(6.65m, 962.23m);

        var december2028 = schedule.Payments.Single(p => p.PaymentNumber == 24);
        var january2029 = schedule.Payments.Single(p => p.PaymentNumber == 25);
        Assert.Equal(new DateTime(2028, 12, 26), december2028.PaymentDate);
        Assert.Equal(new DateTime(2029, 1, 23), january2029.PaymentDate);
        Assert.All(schedule.Payments, p => Assert.True(UsBankCalendar.IsBusinessDay(p.PaymentDate)));
    }

    [Fact]
    public void AsOfBetweenAScheduledDayAndItsShiftedDay_TheShiftedPaymentIsStillAhead()
    {
        // Sat 2027-01-23 is scheduled, Mon 2027-01-25 is the payment. On Sunday the 24th it has not posted.
        var sunday = new DateTime(2027, 1, 24);
        var schedule = LoanAmortizationCalculator.Calculate(
            Principal, 962.23m, 6.65m, PaymentDay, sunday,
            interestMethod: BusinessDay,
            accruedInterest: 261.71m,
            balanceAsOfDate: sunday);

        Assert.Equal(new DateTime(2027, 1, 25), schedule.Payments[0].PaymentDate);
        Assert.Equal(new DateTime(2027, 2, 23), schedule.Payments[1].PaymentDate);
        Assert.Equal(new DateTime(2027, 1, 25), schedule.NextPaymentDate);

        // The same as-of on DailySimple has already moved on to February.
        var plain = LoanAmortizationCalculator.Calculate(
            Principal, 962.23m, 6.65m, PaymentDay, sunday, interestMethod: LoanInterestMethods.DailySimple);
        Assert.Equal(new DateTime(2027, 2, 23), plain.Payments[0].PaymentDate);

        // Once the shifted day is the as-of day it is behind us.
        var monday = LoanAmortizationCalculator.Calculate(
            Principal, 962.23m, 6.65m, PaymentDay, new DateTime(2027, 1, 25), interestMethod: BusinessDay);
        Assert.Equal(new DateTime(2027, 2, 23), monday.Payments[0].PaymentDate);
    }

    [Fact]
    public void AsOfInTheGapWithoutStoredAccrual_AccruesFromThePreviousActualPaymentDate()
    {
        // Sun 2028-01-23 is scheduled and posts Mon 2028-01-24. The previous payment, Thu 2027-12-23, was a
        // business day, so the first period runs 2027-12-23 -> 2028-01-24.
        var sunday = new DateTime(2028, 1, 23);
        var schedule = LoanAmortizationCalculator.Calculate(
            10000m, 400m, 6m, PaymentDay, sunday, interestMethod: BusinessDay);

        var expected = LoanAmortizationCalculator.RoundCents(
            10000m * 0.06m * LoanAmortizationCalculator.ActualActualFraction(new DateTime(2027, 12, 23), new DateTime(2028, 1, 24)));
        Assert.Equal(new DateTime(2028, 1, 24), schedule.Payments[0].PaymentDate);
        Assert.Equal(expected, schedule.Payments[0].InterestPortion);
    }

    [Fact]
    public void AccrualAnchor_UsesTheLastActualPayment_WhenTheScheduledDayHasNotPostedYet()
    {
        // Sun 2028-01-23 as-of is the day of a scheduled payment that posts Monday: the anchor is the prior
        // actual payment (Thu 2027-12-23). One day later the Monday payment has posted.
        Assert.Equal(
            new DateTime(2027, 12, 23),
            LoanAmortizationCalculator.AccrualAnchor(new DateTime(2028, 1, 23), PaymentDay, null, null, BusinessDay));
        Assert.Equal(
            new DateTime(2028, 1, 24),
            LoanAmortizationCalculator.AccrualAnchor(new DateTime(2028, 1, 24), PaymentDay, null, null, BusinessDay));
        Assert.Equal(
            new DateTime(2028, 1, 23),
            LoanAmortizationCalculator.AccrualAnchor(new DateTime(2028, 1, 24), PaymentDay, null, null, LoanInterestMethods.DailySimple));
    }

    [Fact]
    public void AccrualAnchor_BeforeTheShiftedFirstPayment_IsTheStartDate()
    {
        Assert.Equal(Start, LoanAmortizationCalculator.AccrualAnchor(new DateTime(2027, 1, 24), PaymentDay, Start, FirstPayment, BusinessDay));
        Assert.Equal(
            new DateTime(2027, 1, 25),
            LoanAmortizationCalculator.AccrualAnchor(new DateTime(2027, 1, 25), PaymentDay, Start, FirstPayment, BusinessDay));
        Assert.Equal(
            new DateTime(2027, 1, 23),
            LoanAmortizationCalculator.AccrualAnchor(new DateTime(2027, 1, 24), PaymentDay, Start, FirstPayment, LoanInterestMethods.DailySimple));
    }

    [Fact]
    public void DescribeAccrual_AndPayoffBackOut_UseTheShiftedPaymentDate()
    {
        // Jan 24 2027: the Jan 25 payment has not posted, so 32 days have accrued since the Dec 23 funding.
        var asOf = new DateTime(2027, 1, 24);
        var accrual = LoanAmortizationCalculator.DescribeAccrual(
            Principal, 6.65m, PaymentDay, asOf, BusinessDay, null, null, Start, FirstPayment);
        var expected = LoanAmortizationCalculator.RoundCents(
            Principal * 0.0665m * LoanAmortizationCalculator.ActualActualFraction(Start, asOf));
        Assert.True(accrual.AccruedInterestEstimated);
        Assert.Equal(expected, accrual.AccruedInterest);
        Assert.Equal("DailySimpleBusinessDay", accrual.InterestMethod);

        var (principal, accrued) = LoanAmortizationCalculator.PrincipalFromPayoff(
            Principal + expected, 6.65m, PaymentDay, asOf, Start, FirstPayment, BusinessDay);
        Assert.Equal(Principal, principal);
        Assert.Equal(expected, accrued);

        // After the Monday payment the anchor moves to Jan 25.
        var after = LoanAmortizationCalculator.DescribeAccrual(
            Principal, 6.65m, PaymentDay, new DateTime(2027, 2, 1), BusinessDay, null, null, Start, FirstPayment);
        var afterExpected = LoanAmortizationCalculator.RoundCents(
            Principal * 0.0665m * LoanAmortizationCalculator.ActualActualFraction(new DateTime(2027, 1, 25), new DateTime(2027, 2, 1)));
        Assert.Equal(afterExpected, after.AccruedInterest);
    }

    [Fact]
    public void BuildHistory_FromOrigination_ReportsTheShiftedFirstPaymentAsStillAhead()
    {
        // On the Sunday after the scheduled first payment nothing has been paid yet.
        var history = LoanAmortizationCalculator.BuildHistory(
            Principal, 962.23m, 6.65m, PaymentDay, new DateTime(2027, 1, 24),
            Principal, Start, BusinessDay, firstPaymentDate: FirstPayment, maturityDate: Maturity);

        Assert.Empty(history.PastPayments);
        Assert.Equal(new DateTime(2027, 1, 25), history.Remaining.Payments[0].PaymentDate);
        Assert.Equal(60, history.Remaining.Payments.Count);
        Assert.Equal(8735.17m, history.Remaining.TotalInterest);
        Assert.Equal(8735.17m, history.TotalLifetimeInterest);

        var later = LoanAmortizationCalculator.BuildHistory(
            Principal, 962.23m, 6.65m, PaymentDay, new DateTime(2027, 1, 25),
            Principal, Start, BusinessDay, firstPaymentDate: FirstPayment, maturityDate: Maturity);
        Assert.Single(later.PastPayments);
        Assert.Equal(new DateTime(2027, 1, 25), later.PastPayments[0].PaymentDate);
    }

    [Fact]
    public void MaturityOnAWeekend_PaysTheBalloonOnTheNextBusinessDay()
    {
        // 2027-01-23 is a Saturday. Maturity on the scheduled day pays everything on Monday the 25th.
        var schedule = LoanAmortizationCalculator.Calculate(
            1000m, 100m, 6m, PaymentDay, Start,
            interestMethod: BusinessDay,
            maturityDate: FirstPayment,
            firstPaymentDate: FirstPayment,
            accrualStart: Start);

        var only = Assert.Single(schedule.Payments);
        Assert.Equal(new DateTime(2027, 1, 25), only.PaymentDate);
        Assert.Equal(1000m, only.PrincipalPortion);
        Assert.Equal(only.PrincipalPortion + only.InterestPortion, only.PaymentAmount);
        Assert.Equal(new DateTime(2027, 1, 25), schedule.PayoffDate);

        // Once the shifted maturity day has passed nothing remains.
        var done = LoanAmortizationCalculator.Calculate(
            1000m, 100m, 6m, PaymentDay, new DateTime(2027, 1, 25),
            interestMethod: BusinessDay, maturityDate: FirstPayment);
        Assert.Empty(done.Payments);
        var pending = LoanAmortizationCalculator.Calculate(
            1000m, 100m, 6m, PaymentDay, new DateTime(2027, 1, 24),
            interestMethod: BusinessDay, maturityDate: FirstPayment, accruedInterest: 3m, balanceAsOfDate: new DateTime(2027, 1, 24));
        Assert.Single(pending.Payments);
    }

    [Fact]
    public void PaymentThatNeverCoversInterest_ReportsTheShiftedNextPaymentDate()
    {
        var schedule = LoanAmortizationCalculator.Calculate(
            Principal, 10m, 6.65m, PaymentDay, Start,
            interestMethod: BusinessDay, firstPaymentDate: FirstPayment, accrualStart: Start);

        Assert.True(schedule.NeverPaysOff);
        Assert.Equal(new DateTime(2027, 1, 25), schedule.NextPaymentDate);
    }

    [Fact]
    public void WhatIf_OnTheBusinessDayMethod_StillSavesInterestWithExtraPayments()
    {
        var result = LoanAmortizationCalculator.Compare(
            Principal, 962.23m, 6.65m, PaymentDay, Start, extraMonthly: 200m, lumpSum: 0m,
            interestMethod: BusinessDay, maturityDate: Maturity, firstPaymentDate: FirstPayment, accrualStart: Start);

        Assert.Equal(8735.17m, result.Baseline.TotalInterest);
        Assert.True(result.InterestSaved > 0m);
        Assert.True(result.PaymentsSaved > 0);
    }

    [Fact]
    public void SoFiLoanWithoutAMaturityDate_NeedsASixtyFirstPaymentForTheLeftoverCents()
    {
        var schedule = LoanAmortizationCalculator.Calculate(
            Principal, 962.23m, 6.65m, PaymentDay, Start,
            interestMethod: BusinessDay, firstPaymentDate: FirstPayment, accrualStart: Start);

        Assert.Equal(61, schedule.Payments.Count);
        Assert.True(schedule.Payments[^1].PaymentAmount < 962.23m);
        Assert.Equal(0m, schedule.Payments[^1].RemainingBalance);
        Assert.Equal(60, schedule.Payments.Count(p => p.PaymentAmount == 962.23m));
    }
}
