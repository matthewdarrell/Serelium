using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using Xunit;

namespace BudgetApp.Tests.Services;

public class LoanAmortizationCalculatorTests
{
    private static readonly DateTime AsOf = new(2026, 1, 15);

    [Fact]
    public void StandardLoan_SixtyPayments_PrincipalSumsToBalance()
    {
        var result = LoanAmortizationCalculator.Calculate(10000m, 193.33m, 6m, 15, AsOf);

        Assert.False(result.NeverPaysOff);
        Assert.False(result.HitSafetyCap);
        Assert.Equal(60, result.PaymentCount);
        Assert.Equal(1599.68m, result.TotalInterest);
        Assert.Equal(new DateTime(2031, 1, 15), result.PayoffDate);

        Assert.Equal(50.00m, result.Payments[0].InterestPortion);
        Assert.Equal(143.33m, result.Payments[0].PrincipalPortion);
        Assert.Equal(9856.67m, result.Payments[0].RemainingBalance);

        Assert.Equal(49.28m, result.Payments[1].InterestPortion);
        Assert.Equal(144.05m, result.Payments[1].PrincipalPortion);
        Assert.Equal(9712.62m, result.Payments[1].RemainingBalance);

        Assert.Equal(48.56m, result.Payments[2].InterestPortion);
        Assert.Equal(144.77m, result.Payments[2].PrincipalPortion);
        Assert.Equal(9567.85m, result.Payments[2].RemainingBalance);

        Assert.Equal(193.21m, result.Payments[^1].PaymentAmount);
        Assert.Equal(0m, result.Payments[^1].RemainingBalance);
        Assert.Equal(10000m, result.Payments.Sum(p => p.PrincipalPortion));
        Assert.Equal(10000m + 1599.68m, result.Payments.Sum(p => p.PaymentAmount));
    }

    [Fact]
    public void InterestRoundsHalfCentAwayFromZero()
    {
        var result = LoanAmortizationCalculator.Calculate(10001m, 500m, 6m, 15, AsOf);

        Assert.Equal(50.01m, result.Payments[0].InterestPortion);
    }

    [Fact]
    public void ZeroInterest_PaysOffInEvenPayments()
    {
        var result = LoanAmortizationCalculator.Calculate(1000m, 300m, 0m, 15, AsOf);

        Assert.Equal(4, result.PaymentCount);
        Assert.Equal(0m, result.TotalInterest);
        Assert.Equal(new[] { 300m, 300m, 300m, 100m }, result.Payments.Select(p => p.PaymentAmount).ToArray());
        Assert.Equal(1000m, result.Payments.Sum(p => p.PrincipalPortion));
        Assert.All(result.Payments, p => Assert.Equal(0m, p.InterestPortion));
    }

    [Fact]
    public void PaymentBelowInterest_DoesNotLoopAndFlagsNeverPaysOff()
    {
        var result = LoanAmortizationCalculator.Calculate(10000m, 49.99m, 6m, 15, AsOf);

        Assert.True(result.NeverPaysOff);
        Assert.False(result.HitSafetyCap);
        Assert.Empty(result.Payments);
        Assert.Null(result.PayoffDate);
        Assert.Null(result.TotalInterest);
        Assert.Null(result.PaymentCount);
        Assert.Equal(new DateTime(2026, 2, 15), result.NextPaymentDate);
    }

    [Fact]
    public void PaymentEqualToInterest_NeverPaysOff()
    {
        var result = LoanAmortizationCalculator.Calculate(10000m, 50m, 6m, 15, AsOf);

        Assert.True(result.NeverPaysOff);
        Assert.Empty(result.Payments);
        Assert.Null(result.PayoffDate);
    }

    [Fact]
    public void NonPositivePayment_NeverPaysOff()
    {
        var result = LoanAmortizationCalculator.Calculate(1000m, 0m, 0m, 15, AsOf);

        Assert.True(result.NeverPaysOff);
        Assert.Empty(result.Payments);
    }

    [Fact]
    public void FinalPayment_IsTheRoundedRemainder()
    {
        var result = LoanAmortizationCalculator.Calculate(100m, 33.33m, 0m, 15, AsOf);

        // 33.33 does not cover the 33.34 left after two payments, so the last cent is its own payment.
        Assert.Equal(new[] { 33.33m, 33.33m, 33.33m, 0.01m }, result.Payments.Select(p => p.PaymentAmount).ToArray());
        Assert.Equal(100m, result.Payments.Sum(p => p.PrincipalPortion));
        Assert.Equal(0m, result.Payments[^1].RemainingBalance);
    }

    [Fact]
    public void PaymentDay31_ClampsAndReturnsToTheRealDay()
    {
        var result = LoanAmortizationCalculator.Calculate(500m, 100m, 0m, 31, new DateTime(2026, 1, 15));

        Assert.Equal(
            new[]
            {
                new DateTime(2026, 1, 31),
                new DateTime(2026, 2, 28),
                new DateTime(2026, 3, 31),
                new DateTime(2026, 4, 30),
                new DateTime(2026, 5, 31)
            },
            result.Payments.Select(p => p.PaymentDate).ToArray());
    }

    [Fact]
    public void NextPayment_IsStrictlyAfterAsOf()
    {
        Assert.Equal(new DateTime(2026, 2, 28), LoanAmortizationCalculator.NextPaymentDate(new DateTime(2026, 1, 31), 31));
        Assert.Equal(new DateTime(2026, 3, 31), LoanAmortizationCalculator.NextPaymentDate(new DateTime(2026, 2, 28), 31));
        Assert.Equal(new DateTime(2026, 2, 28), LoanAmortizationCalculator.NextPaymentDate(new DateTime(2026, 2, 27), 31));
    }

    [Fact]
    public void SafetyCap_StopsAt1200()
    {
        var result = LoanAmortizationCalculator.Calculate(10000m, 0.01m, 0m, 1, AsOf);

        Assert.True(result.HitSafetyCap);
        Assert.True(result.NeverPaysOff);
        Assert.Equal(1200, result.Payments.Count);
        Assert.Null(result.PayoffDate);
        Assert.Null(result.TotalInterest);
    }

    [Fact]
    public void CallerMaxPayments_TruncatesWithoutTheSafetyFlag()
    {
        var result = LoanAmortizationCalculator.Calculate(10000m, 193.33m, 6m, 15, AsOf, maxPayments: 3);

        Assert.Equal(3, result.Payments.Count);
        Assert.False(result.NeverPaysOff);
        Assert.False(result.HitSafetyCap);
        Assert.Null(result.PayoffDate);
        Assert.Null(result.TotalInterest);
    }

    [Fact]
    public void WhatIf_ExtraMonthlyAndLumpSum_SaveInterest()
    {
        var compared = LoanAmortizationCalculator.Compare(10000m, 193.33m, 6m, 15, AsOf, extraMonthly: 50m, lumpSum: 1000m);

        Assert.True(compared.Baseline.PaysOff);
        Assert.True(compared.Scenario.PaysOff);
        Assert.Equal(60, compared.Baseline.Payments);
        Assert.Equal(1599.68m, compared.Baseline.TotalInterest);
        Assert.True(compared.Scenario.Payments < compared.Baseline.Payments);
        Assert.True(compared.InterestSaved > 0);
        Assert.Equal(compared.Baseline.Payments - compared.Scenario.Payments, compared.PaymentsSaved);
        Assert.True(compared.Scenario.PayoffDate < compared.Baseline.PayoffDate);
    }

    [Fact]
    public void LumpSum_AtLeastTheBalance_PaysOffImmediately()
    {
        var result = LoanAmortizationCalculator.Calculate(10000m, 193.33m, 6m, 15, AsOf, lumpSum: 10000m);

        Assert.True(result.PaidOffImmediately);
        Assert.Equal(AsOf, result.PayoffDate);
        Assert.Equal(0, result.PaymentCount);
        Assert.Equal(0m, result.TotalInterest);
        Assert.Empty(result.Payments);
    }

    [Fact]
    public void WhatIf_BaselineNeverPaysOff_ScenarioDoes_SavingsStayNull()
    {
        var compared = LoanAmortizationCalculator.Compare(10000m, 50m, 6m, 15, AsOf, extraMonthly: 143.33m, lumpSum: 0m);

        Assert.False(compared.Baseline.PaysOff);
        Assert.Null(compared.Baseline.PayoffDate);
        Assert.True(compared.Scenario.PaysOff);
        Assert.NotNull(compared.Scenario.PayoffDate);
        Assert.Null(compared.InterestSaved);
        Assert.Null(compared.PaymentsSaved);
    }

    [Fact]
    public void NegativeExtraOrLump_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LoanAmortizationCalculator.Calculate(1000m, 100m, 5m, 1, AsOf, extraMonthly: -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LoanAmortizationCalculator.Calculate(1000m, 100m, 5m, 1, AsOf, lumpSum: -1m));
    }

    [Fact]
    public void InterestThisYear_SumsPaymentsOnOrBeforeAsOf()
    {
        // Start 2026-01-01, payment day 15: the first payment is one full month later, 2026-02-15.
        var included = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 193.33m, 6m, 15, new DateTime(2026, 2, 20));
        Assert.Equal(50.00m, included.Amount);
        Assert.Equal(LoanAmortizationCalculator.InterestEstimateNote, included.Note);

        var onTheDay = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 193.33m, 6m, 15, new DateTime(2026, 2, 15));
        Assert.Equal(50.00m, onTheDay.Amount);

        var before = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 193.33m, 6m, 15, new DateTime(2026, 2, 14));
        Assert.Equal(0m, before.Amount);
        Assert.Equal(LoanAmortizationCalculator.InterestEstimateNote, before.Note);

        var startOnPaymentDay = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 15), 193.33m, 6m, 15, new DateTime(2026, 1, 20));
        Assert.Equal(0m, startOnPaymentDay.Amount);
    }

    [Fact]
    public void InterestThisYear_MissingHistory_IsNullWithAReason()
    {
        var missing = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            null, null, 193.33m, 6m, 15, AsOf);

        Assert.Null(missing.Amount);
        Assert.Equal(LoanAmortizationCalculator.InterestEstimateNeedsHistory, missing.Note);
    }

    [Fact]
    public void InterestThisYear_OriginalScheduleThatDoesNotPayOff_HasNoAmount()
    {
        var estimate = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 50m, 6m, 15, AsOf);

        Assert.Null(estimate.Amount);
        Assert.Equal("original schedule does not pay off at the current payment and rate", estimate.Note);
    }

    [Fact]
    public void Drift_WarnsWhenThePrincipalDiffersByMoreThanFiveDollars()
    {
        var exactlyFive = Drift(stored: 10005m, original: 10000m);
        var justOver = Drift(stored: 10005.01m, original: 10000m);
        Assert.False(exactlyFive.IsDrift);
        Assert.Equal(LoanAmortizationCalculator.DriftTolerance, exactlyFive.Threshold);
        Assert.True(justOver.IsDrift);

        var exactlyFiveLower = Drift(stored: 9995m, original: 10000m);
        var justUnder = Drift(stored: 9994.99m, original: 10000m);
        Assert.False(exactlyFiveLower.IsDrift);
        Assert.True(justUnder.IsDrift);
        Assert.Equal(10000m, justUnder.ExpectedBalance);
    }

    [Fact]
    public void PaidOffProgress_ClampsAndTreatsOverBalanceAsZeroPaid()
    {
        var (paid, percent) = LoanAmortizationCalculator.PaidOffProgress(2500m, 10000m);
        Assert.Equal(7500m, paid);
        Assert.Equal(75.0m, percent);

        var (none, zeroPercent) = LoanAmortizationCalculator.PaidOffProgress(12000m, 10000m);
        Assert.Equal(0m, none);
        Assert.Equal(0m, zeroPercent);

        var (emptyPaid, emptyPercent) = LoanAmortizationCalculator.PaidOffProgress(0m, null);
        Assert.Null(emptyPaid);
        Assert.Null(emptyPercent);

        Assert.Equal(100m, LoanAmortizationCalculator.PaidOffProgress(0m, 0m).PercentPaidOff);
        Assert.Equal(0m, LoanAmortizationCalculator.PaidOffProgress(10m, 0m).PercentPaidOff);
    }

    [Fact]
    public void ValidateLoanFields_RejectsBadRateDayPaymentAndSelfPay()
    {
        Assert.Null(LoanAmortizationCalculator.ValidateLoanFields(1000m, 100m, 5.5m, 15, 1000m, 4, 9));
        Assert.Null(LoanAmortizationCalculator.ValidateLoanFields(1000m, 0m, 0m, 1, null, null, 0));
        Assert.Contains("999.99", LoanAmortizationCalculator.ValidateLoanFields(1m, 1m, 1000m, 1, null, null, 0));
        Assert.Contains("negative", LoanAmortizationCalculator.ValidateLoanFields(1m, -1m, 1m, 1, null, null, 0));
        Assert.Contains("1 and 31", LoanAmortizationCalculator.ValidateLoanFields(1m, 1m, 1m, 0, null, null, 0));
        Assert.Contains("cannot pay itself", LoanAmortizationCalculator.ValidateLoanFields(1m, 1m, 1m, 1, null, 9, 9));
        Assert.Contains("Original amount", LoanAmortizationCalculator.ValidateLoanFields(1m, 1m, 1m, 1, -5m, null, 0));
    }

    [Fact]
    public void Warnings_FlagZeroApr_AndOmitItWhenTheRateIsSet()
    {
        var zero = LoanAmortizationCalculator.BuildWarnings(
            1000m, 100m, 0m, 15, 4, null, null, AsOf);
        var flagged = Assert.Single(zero, w => w.Code == LoanWarningCodes.InterestRateMissing);
        Assert.Equal(LoanAmortizationCalculator.InterestRateMissingMessage, flagged.Message);

        var priced = LoanAmortizationCalculator.BuildWarnings(
            1000m, 100m, 5.5m, 15, 4, null, null, AsOf);
        Assert.DoesNotContain(priced, w => w.Code == LoanWarningCodes.InterestRateMissing);
    }

    [Fact]
    public void Warnings_CoverInterest_MissingAccount_AndDrift()
    {
        var never = LoanAmortizationCalculator.BuildWarnings(
            10000m, 50m, 6m, 15, null, null, null, AsOf);
        Assert.Contains(never, w => w.Code == LoanWarningCodes.PaymentDoesNotCoverInterest);
        Assert.Contains(never, w => w.Code == LoanWarningCodes.MissingPaymentAccount);

        var drift = LoanAmortizationCalculator.BuildWarnings(
            10200.01m, 193.33m, 6m, 15, 4,
            10000m, new DateTime(2026, 6, 1), new DateTime(2026, 1, 10));
        Assert.Contains(drift, w => w.Code == LoanWarningCodes.BalanceDrift
            && w.Message == "Your actual principal is $200.01 higher than the original schedule expects ($10,200.01 vs $10,000.00).");
        Assert.DoesNotContain(drift, w => w.Code == LoanWarningCodes.MissingPaymentAccount);
    }

    [Fact]
    public void ResolveCategoryId_PrefersLoanRepaymentThenLoanThenUncategorizedThenZero()
    {
        var categories = new List<Category>
        {
            new() { Id = 1, Name = "Groceries", IsActive = true },
            new() { Id = 2, Name = "Debt", IsActive = false },
            new() { Id = 3, Name = "Loan", IsActive = true },
            new() { Id = 4, Name = "loan repayment", IsActive = true }
        };

        Assert.Equal(4, LoanAmortizationCalculator.ResolveCategoryId(categories));

        categories.RemoveAt(3);
        Assert.Equal(3, LoanAmortizationCalculator.ResolveCategoryId(categories));

        categories[2].IsActive = false;
        Assert.Equal(3, LoanAmortizationCalculator.ResolveCategoryId(categories));

        categories.RemoveAt(2);
        Assert.Equal(2, LoanAmortizationCalculator.ResolveCategoryId(categories));

        categories.RemoveAll(c => c.Name == "Debt");
        categories.Add(new Category { Id = 9, Name = "Uncategorized", IsActive = true });
        Assert.Equal(9, LoanAmortizationCalculator.ResolveCategoryId(categories));

        Assert.Equal(0, LoanAmortizationCalculator.ResolveCategoryId(new[] { new Category { Id = 1, Name = "Groceries", IsActive = true } }));
    }

    private static readonly DateTime LoanAsOf = new(2026, 12, 15);
    private const decimal LoanPrincipal = 27682.06m;
    private const decimal LoanPayment = 1078.33m;
    private const decimal LoanApr = 12.40m;

    [Fact]
    public void DailySimple_PersonalLoanNextPayment_SplitsInterestAndPrincipal()
    {
        var result = LoanAmortizationCalculator.Calculate(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple);

        var next = Assert.Single(result.Payments, payment => payment.PaymentNumber == 1);
        Assert.Equal(new DateTime(2027, 1, 5), next.PaymentDate);
        Assert.Equal(291.53m, next.InterestPortion);
        Assert.Equal(786.80m, next.PrincipalPortion);
        Assert.Equal(LoanPayment, next.PaymentAmount);
        Assert.Equal(LoanPrincipal, result.Payments.Sum(payment => payment.PrincipalPortion));
        Assert.Equal(0m, result.Payments[^1].RemainingBalance);
        Assert.Equal(result.Payments[^1].PrincipalPortion + result.Payments[^1].InterestPortion, result.Payments[^1].PaymentAmount);
        Assert.True(result.PaysOff);
        Assert.Equal(new DateTime(2029, 6, 5), result.PayoffDate);
        Assert.Equal(30, result.PaymentCount);
        Assert.Equal(1060.83m, result.Payments[^1].PaymentAmount);
        Assert.Equal(4650.34m, result.TotalInterest);

        var withAccrued = LoanAmortizationCalculator.Calculate(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: 94.04m,
            balanceAsOfDate: LoanAsOf);
        Assert.Equal(result.PayoffDate, withAccrued.PayoffDate);
        Assert.Equal(result.PaymentCount, withAccrued.PaymentCount);
        Assert.Equal(result.TotalInterest, withAccrued.TotalInterest);
        Assert.Equal(291.53m, withAccrued.Payments[0].InterestPortion);
        Assert.Equal(786.80m, withAccrued.Payments[0].PrincipalPortion);
    }

    [Fact]
    public void DailySimple_BacksPrincipalOutOfPayoff_AndEstimatesAccrued()
    {
        var (principal, accrued) = LoanAmortizationCalculator.PrincipalFromPayoff(27776.10m, LoanApr, 5, LoanAsOf);
        Assert.Equal(27682.06m, principal);
        Assert.Equal(94.04m, accrued);

        var estimated = LoanAmortizationCalculator.DescribeAccrual(
            LoanPrincipal, LoanApr, 5, LoanAsOf, LoanInterestMethods.DailySimple, null, null);
        Assert.True(estimated.AccruedInterestEstimated);
        Assert.Equal(94.04m, estimated.AccruedInterest);
        Assert.Equal(27776.10m, estimated.PayoffBalance);

        var monthly = LoanAmortizationCalculator.DescribeAccrual(1000m, 6m, 15, LoanAsOf, null, null, null);
        Assert.False(monthly.AccruedInterestEstimated);
        Assert.Equal(0m, monthly.AccruedInterest);
        Assert.Equal(1000m, monthly.PayoffBalance);

        var zero = LoanAmortizationCalculator.PrincipalFromPayoff(500m, 0m, 5, LoanAsOf);
        Assert.Equal(500m, zero.Principal);
        Assert.Equal(0m, zero.Accrued);
    }

    [Fact]
    public void DailySimple_StoredAccrual_MatchesLastPaymentInterest_WhenConsistent()
    {
        var fromLastPayment = LoanAmortizationCalculator.Calculate(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple);

        var exactAccrued = LoanPrincipal * LoanApr / 100m / 365m * 10m;
        var fromStoredExact = LoanAmortizationCalculator.Calculate(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: exactAccrued,
            balanceAsOfDate: LoanAsOf);

        var fromRounded = LoanAmortizationCalculator.Calculate(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: 94.04m,
            balanceAsOfDate: LoanAsOf);

        Assert.Equal(fromLastPayment.Payments[0].InterestPortion, fromStoredExact.Payments[0].InterestPortion);
        Assert.Equal(291.53m, fromRounded.Payments[0].InterestPortion);
        Assert.Equal(291.53m, fromLastPayment.Payments[0].InterestPortion);
    }

    [Fact]
    public void DailySimple_History_PastRowsStartAfterTheStartDate()
    {
        var history = LoanAmortizationCalculator.BuildHistory(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, new DateTime(2024, 6, 3),
            LoanInterestMethods.DailySimple,
            94.04m, LoanAsOf);

        Assert.Equal(new DateTime(2024, 7, 5), history.PastPayments[0].PaymentDate);
        Assert.Equal(520.39m, history.PastPayments[0].InterestPortion);
        Assert.Equal(557.94m, history.PastPayments[0].PrincipalPortion);
        Assert.Equal(47442.06m, history.PastPayments[0].RemainingBalance);
        Assert.All(history.PastPayments, payment => Assert.True(payment.IsPast));
        Assert.Equal(new DateTime(2026, 12, 5), history.PastPayments[^1].PaymentDate);
        Assert.Equal(290.16m, history.PastPayments[^1].InterestPortion);
        Assert.Equal(788.17m, history.PastPayments[^1].PrincipalPortion);
        Assert.Equal(27682.06m, history.PastPayments[^1].RemainingBalance);
        Assert.Null(history.PastPayments[^1].BalanceAdjustment);
        Assert.Equal(30, history.PastPayments.Count);
        Assert.True(history.Remaining.Payments[0].IsNext);
        Assert.DoesNotContain(history.Remaining.Payments.Skip(1), payment => payment.IsNext);
        Assert.Equal(LoanPrincipal, history.ActualPrincipal);
        Assert.Equal(27682.06m, history.OriginalScheduleExpectedPrincipal);
        Assert.Equal(0m, history.Difference);
        Assert.Null(history.AdjustmentApplied);
        Assert.Contains("reproduce the actual principal", history.Note);
        Assert.Contains("Past rows are estimates", history.Note);
        Assert.Equal(history.PastPayments.Sum(payment => payment.InterestPortion), history.LifetimeInterestPaidEstimate);

        var omitted = LoanAmortizationCalculator.BuildHistory(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, new DateTime(2024, 6, 3),
            LoanInterestMethods.DailySimple, 94.04m, LoanAsOf, includePast: false);
        Assert.Empty(omitted.PastPayments);
        Assert.Equal(history.LifetimeInterestPaidEstimate, omitted.LifetimeInterestPaidEstimate);
        Assert.Equal(history.OriginalScheduleExpectedPrincipal, omitted.OriginalScheduleExpectedPrincipal);

        var missing = LoanAmortizationCalculator.BuildHistory(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf, null, null, LoanInterestMethods.DailySimple);
        Assert.Empty(missing.PastPayments);
        Assert.Equal(LoanAmortizationCalculator.HistoryNeedsStart, missing.Note);
        Assert.Null(missing.LifetimeInterestPaidEstimate);
    }

    [Fact]
    public void Drift_ComparesPrincipal_NotPayoff()
    {
        var history = LoanAmortizationCalculator.BuildHistory(
            0m, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, new DateTime(2024, 6, 3), LoanInterestMethods.DailySimple);
        var expected = history.OriginalScheduleExpectedPrincipal!.Value;
        var onSchedule = LoanAmortizationCalculator.Drift(
            expected, 48000m, new DateTime(2024, 6, 3), LoanPayment, LoanApr, 5, LoanAsOf,
            LoanInterestMethods.DailySimple);
        Assert.True(onSchedule.CanEvaluate);
        Assert.False(onSchedule.IsDrift);
        Assert.Equal(expected, onSchedule.ExpectedBalance);

        var payoffWouldDiffer = expected + 94.04m;
        var stillPrincipal = LoanAmortizationCalculator.Drift(
            expected, 48000m, new DateTime(2024, 6, 3), LoanPayment, LoanApr, 5, LoanAsOf,
            LoanInterestMethods.DailySimple);
        Assert.False(stillPrincipal.IsDrift);
        Assert.NotEqual(payoffWouldDiffer, stillPrincipal.ExpectedBalance);
    }

    [Fact]
    public void DailySimple_PersonalLoanEndToEnd_AnchorsPastRowsAndMaturesOnTheFinalPayment()
    {
        var start = new DateTime(2024, 6, 3);
        var maturity = new DateTime(2029, 6, 5);
        var history = LoanAmortizationCalculator.BuildHistory(
            LoanPrincipal, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, start,
            LoanInterestMethods.DailySimple,
            94.04m, LoanAsOf,
            includePast: true,
            firstPaymentDate: null,
            maturityDate: maturity);

        var first = history.PastPayments[0];
        Assert.Equal(new DateTime(2024, 7, 5), first.PaymentDate);
        Assert.Equal(520.39m, first.InterestPortion);
        Assert.Equal(557.94m, first.PrincipalPortion);
        Assert.Equal(47442.06m, first.RemainingBalance);

        Assert.Equal(30, history.PastPayments.Count);
        var row30 = history.PastPayments[29];
        Assert.Equal(new DateTime(2026, 12, 5), row30.PaymentDate);
        Assert.Equal(290.16m, row30.InterestPortion);
        Assert.Equal(788.17m, row30.PrincipalPortion);
        Assert.Equal(27682.06m, row30.RemainingBalance);
        Assert.Null(row30.BalanceAdjustment);
        Assert.Null(history.AdjustmentApplied);
        Assert.Equal(0m, history.Difference);

        var drift = LoanAmortizationCalculator.BuildWarnings(
            LoanPrincipal, LoanPayment, LoanApr, 5, 4,
            48000m, start, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            firstPaymentDate: null,
            maturityDate: maturity);
        Assert.DoesNotContain(drift, warning => warning.Code == LoanWarningCodes.BalanceDrift);

        var next = history.Remaining.Payments[0];
        Assert.True(next.IsNext);
        Assert.Equal(new DateTime(2027, 1, 5), next.PaymentDate);
        Assert.Equal(291.53m, next.InterestPortion);
        Assert.Equal(786.80m, next.PrincipalPortion);
        Assert.Equal(LoanPayment, next.PaymentAmount);

        Assert.Equal(30, history.Remaining.Payments.Count);
        var final = history.Remaining.Payments[^1];
        Assert.Equal(maturity, final.PaymentDate);
        Assert.Equal(1060.83m, final.PaymentAmount);
        Assert.Equal(0m, final.RemainingBalance);
        Assert.DoesNotContain(history.Remaining.Payments, payment => payment.PaymentDate > maturity);
        Assert.Equal(60, history.PastPayments.Count + history.Remaining.Payments.Count);
        Assert.Equal(4650.34m, history.Remaining.TotalInterest);
    }

    [Fact]
    public void ActualActual_DiffersFrom365AcrossALeapYear_AndMatchesInsideANonLeapYear()
    {
        var decToJan = LoanAmortizationCalculator.ActualActualFraction(new DateTime(2027, 12, 5), new DateTime(2028, 1, 5));
        var split = 27m / 365m + 4m / 366m;
        Assert.True(Math.Abs(decToJan - split) < 0.000000000001m);
        Assert.NotEqual(31m / 365m, decToJan);

        var leapFebruary = LoanAmortizationCalculator.ActualActualFraction(new DateTime(2028, 2, 5), new DateTime(2028, 3, 5));
        Assert.Equal(29m / 366m, leapFebruary);
        Assert.NotEqual(29m / 365m, leapFebruary);

        var nonLeap = LoanAmortizationCalculator.ActualActualFraction(new DateTime(2026, 12, 5), new DateTime(2027, 1, 5));
        Assert.Equal(
            LoanAmortizationCalculator.RoundCents(10000m * 0.12m * (31m / 365m)),
            LoanAmortizationCalculator.RoundCents(10000m * 0.12m * nonLeap));

        var result = LoanAmortizationCalculator.Calculate(
            10000m, 500m, 12m, 5, new DateTime(2027, 12, 5),
            interestMethod: LoanInterestMethods.DailySimple);
        var fraction = 27m / 365m + 4m / 366m;
        var interest = LoanAmortizationCalculator.RoundCents(10000m * 0.12m * fraction);
        var interest365 = LoanAmortizationCalculator.RoundCents(10000m * 0.12m * (31m / 365m));
        Assert.Equal(new DateTime(2028, 1, 5), result.Payments[0].PaymentDate);
        Assert.Equal(interest, result.Payments[0].InterestPortion);
        Assert.NotEqual(interest365, result.Payments[0].InterestPortion);

        var february = LoanAmortizationCalculator.Calculate(
            10000m, 500m, 12m, 5, new DateTime(2028, 2, 5),
            interestMethod: LoanInterestMethods.DailySimple);
        Assert.Equal(new DateTime(2028, 3, 5), february.Payments[0].PaymentDate);
        Assert.Equal(LoanAmortizationCalculator.RoundCents(10000m * 0.12m * (29m / 366m)), february.Payments[0].InterestPortion);
    }

    [Fact]
    public void DefaultFirstPayment_IsOneFullMonthAfterTheStart_UnlessStored()
    {
        Assert.Equal(new DateTime(2024, 7, 5), LoanAmortizationCalculator.DefaultFirstPaymentDate(new DateTime(2024, 6, 3), 5));
        Assert.Equal(new DateTime(2024, 8, 5), LoanAmortizationCalculator.DefaultFirstPaymentDate(new DateTime(2024, 6, 10), 5));

        var derived = LoanAmortizationCalculator.EffectiveFirstPayment(new DateTime(2024, 6, 3), null, 5);
        Assert.Equal(new DateTime(2024, 7, 5), derived.Date);
        Assert.False(derived.Stored);

        var stored = LoanAmortizationCalculator.EffectiveFirstPayment(new DateTime(2024, 6, 3), new DateTime(2024, 7, 20), 5);
        Assert.Equal(new DateTime(2024, 7, 20), stored.Date);
        Assert.True(stored.Stored);

        var schedule = LoanAmortizationCalculator.Calculate(
            1000m, 100m, 0m, 5, new DateTime(2024, 6, 3),
            firstPaymentDate: new DateTime(2024, 7, 20),
            accrualStart: new DateTime(2024, 6, 3));
        Assert.Equal(new DateTime(2024, 7, 20), schedule.Payments[0].PaymentDate);
        Assert.Equal(new DateTime(2024, 8, 5), schedule.Payments[1].PaymentDate);
    }

    [Fact]
    public void Maturity_ForcesABalloon_AndEarlyPayoffOmitsTheMaturityRow()
    {
        var balloon = LoanAmortizationCalculator.Calculate(
            10000m, 100m, 0m, 15, new DateTime(2026, 1, 1),
            maturityDate: new DateTime(2026, 4, 15));
        Assert.Equal(4, balloon.Payments.Count);
        Assert.Equal(new[] { new DateTime(2026, 1, 15), new DateTime(2026, 2, 15), new DateTime(2026, 3, 15), new DateTime(2026, 4, 15) },
            balloon.Payments.Select(payment => payment.PaymentDate).ToArray());
        Assert.Equal(100m, balloon.Payments[0].PaymentAmount);
        Assert.Equal(9700m, balloon.Payments[3].PaymentAmount);
        Assert.Equal(0m, balloon.Payments[3].RemainingBalance);
        Assert.True(balloon.PaysOff);
        Assert.False(balloon.NeverPaysOff);

        var early = LoanAmortizationCalculator.Calculate(
            250m, 100m, 0m, 15, new DateTime(2026, 1, 1),
            maturityDate: new DateTime(2026, 12, 15));
        Assert.Equal(3, early.Payments.Count);
        Assert.Equal(new DateTime(2026, 3, 15), early.Payments[^1].PaymentDate);
        Assert.Equal(50m, early.Payments[^1].PaymentAmount);
        Assert.DoesNotContain(early.Payments, payment => payment.PaymentDate == new DateTime(2026, 12, 15));

        var offCycle = LoanAmortizationCalculator.Calculate(
            450m, 100m, 0m, 15, new DateTime(2026, 1, 1),
            maturityDate: new DateTime(2026, 4, 20));
        Assert.Equal(new DateTime(2026, 4, 15), offCycle.Payments[^2].PaymentDate);
        Assert.Equal(100m, offCycle.Payments[^2].PaymentAmount);
        Assert.Equal(new DateTime(2026, 4, 20), offCycle.Payments[^1].PaymentDate);
        Assert.Equal(50m, offCycle.Payments[^1].PaymentAmount);
        Assert.Equal(0m, offCycle.Payments[^1].RemainingBalance);
        Assert.DoesNotContain(offCycle.Payments, payment => payment.PaymentDate > new DateTime(2026, 4, 20));
    }

    [Fact]
    public void History_AdjustsTheLastPastRow_AndDriftUsesFiveDollars()
    {
        var start = new DateTime(2024, 6, 3);
        var adjusted = LoanAmortizationCalculator.BuildHistory(
            27780.87m, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, start, LoanInterestMethods.DailySimple);
        Assert.Equal(27682.06m, adjusted.OriginalScheduleExpectedPrincipal);
        Assert.Equal(98.81m, adjusted.Difference);
        Assert.Equal(98.81m, adjusted.AdjustmentApplied);
        Assert.Equal(27780.87m, adjusted.PastPayments[^1].RemainingBalance);
        Assert.Equal(98.81m, adjusted.PastPayments[^1].BalanceAdjustment);
        Assert.Contains("adjustment of $98.81", adjusted.Note);

        var drift = LoanAmortizationCalculator.BuildWarnings(
            27780.87m, LoanPayment, LoanApr, 5, 4,
            48000m, start, LoanAsOf,
            interestMethod: LoanInterestMethods.DailySimple);
        Assert.Contains(drift, warning => warning.Code == LoanWarningCodes.BalanceDrift
            && warning.Message == "Your actual principal is $98.81 higher than the original schedule expects ($27,780.87 vs $27,682.06).");

        var withinFive = LoanAmortizationCalculator.BuildHistory(
            27683.87m, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, start, LoanInterestMethods.DailySimple);
        Assert.Equal(1.81m, withinFive.Difference);
        Assert.Equal(1.81m, withinFive.AdjustmentApplied);
        Assert.Equal(27683.87m, withinFive.PastPayments[^1].RemainingBalance);
        var quiet = LoanAmortizationCalculator.Drift(
            27683.87m, 48000m, start, LoanPayment, LoanApr, 5, LoanAsOf, LoanInterestMethods.DailySimple);
        Assert.True(quiet.CanEvaluate);
        Assert.False(quiet.IsDrift);

        var omitted = LoanAmortizationCalculator.BuildHistory(
            27780.87m, LoanPayment, LoanApr, 5, LoanAsOf,
            48000m, start, LoanInterestMethods.DailySimple, includePast: false);
        Assert.Empty(omitted.PastPayments);
        Assert.Equal(98.81m, omitted.AdjustmentApplied);
        Assert.Equal(adjusted.LifetimeInterestPaidEstimate, omitted.LifetimeInterestPaidEstimate);
    }

    [Fact]
    public void TotalLifetimeInterest_NewLoan_EqualsInterestLeft_AndIsExact()
    {
        var asOf = new DateTime(2026, 3, 1);
        var history = LoanAmortizationCalculator.BuildHistory(
            10000m, 200m, 5m, 1, asOf, 10000m, asOf);

        Assert.Empty(history.PastPayments);
        Assert.Equal(0m, history.LifetimeInterestPaidEstimate);
        Assert.NotNull(history.Remaining.TotalInterest);
        Assert.Equal(history.Remaining.TotalInterest, history.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestExactNote, history.TotalLifetimeInterestNote);
    }

    [Fact]
    public void TotalLifetimeInterest_MidTerm_AddsEstimatedPastToInterestLeft()
    {
        var asOf = new DateTime(2026, 6, 15);
        var start = new DateTime(2025, 1, 1);
        var history = LoanAmortizationCalculator.BuildHistory(
            8000m, 250m, 7m, 10, asOf, 12000m, start);

        Assert.NotEmpty(history.PastPayments);
        Assert.True(history.LifetimeInterestPaidEstimate > 0m);
        Assert.NotNull(history.Remaining.TotalInterest);
        Assert.Equal(
            history.LifetimeInterestPaidEstimate + history.Remaining.TotalInterest,
            history.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestEstimatedNote, history.TotalLifetimeInterestNote);

        var omitted = LoanAmortizationCalculator.BuildHistory(
            8000m, 250m, 7m, 10, asOf, 12000m, start, includePast: false);
        Assert.Empty(omitted.PastPayments);
        Assert.Equal(history.LifetimeInterestPaidEstimate, omitted.LifetimeInterestPaidEstimate);
        Assert.Equal(history.TotalLifetimeInterest, omitted.TotalLifetimeInterest);
        Assert.Equal(history.TotalLifetimeInterestNote, omitted.TotalLifetimeInterestNote);
    }

    [Fact]
    public void TotalLifetimeInterest_WhenTheLoanDoesNotPayOff_IsNull()
    {
        var history = LoanAmortizationCalculator.BuildHistory(
            10000m, 10m, 12m, 15, new DateTime(2026, 6, 15), 10000m, new DateTime(2024, 1, 1));

        Assert.True(history.Remaining.NeverPaysOff);
        Assert.Null(history.Remaining.TotalInterest);
        Assert.Null(history.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestDoesNotPayOffNote, history.TotalLifetimeInterestNote);
    }

    [Fact]
    public void TotalLifetimeInterest_MissingOriginalTerms_StaysNullUnlessNoPaymentIsDue()
    {
        var asOf = new DateTime(2026, 6, 15);
        var midTerm = LoanAmortizationCalculator.BuildHistory(
            8000m, 250m, 7m, 10, asOf, null, null);

        Assert.Null(midTerm.LifetimeInterestPaidEstimate);
        Assert.NotNull(midTerm.Remaining.TotalInterest);
        Assert.Null(midTerm.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestUnknownPastNote, midTerm.TotalLifetimeInterestNote);
        Assert.Equal(LoanAmortizationCalculator.HistoryNeedsStart, midTerm.Note);

        var notDue = LoanAmortizationCalculator.BuildHistory(
            5000m, 200m, 6m, 15, new DateTime(2026, 6, 1), null, new DateTime(2026, 6, 1));
        Assert.Null(notDue.LifetimeInterestPaidEstimate);
        Assert.NotNull(notDue.Remaining.TotalInterest);
        Assert.Equal(notDue.Remaining.TotalInterest, notDue.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestExactNote, notDue.TotalLifetimeInterestNote);

        var startedUnknown = LoanAmortizationCalculator.BuildHistory(
            5000m, 200m, 6m, 15, asOf, 9000m, null);
        Assert.Null(startedUnknown.LifetimeInterestPaidEstimate);
        Assert.NotNull(startedUnknown.Remaining.TotalInterest);
        Assert.Null(startedUnknown.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestUnknownPastNote, startedUnknown.TotalLifetimeInterestNote);

        var doesNotPayOff = LoanAmortizationCalculator.BuildHistory(
            10000m, 10m, 12m, 15, asOf, null, null);
        Assert.Null(doesNotPayOff.Remaining.TotalInterest);
        Assert.Null(doesNotPayOff.TotalLifetimeInterest);
        Assert.Equal(LoanAmortizationCalculator.TotalLifetimeInterestDoesNotPayOffNote, doesNotPayOff.TotalLifetimeInterestNote);
    }

    [Fact]
    public void ValidateScheduleDates_RequiresFirstAfterStart_AndMaturityOnOrAfterFirst()
    {
        Assert.Null(LoanAmortizationCalculator.ValidateScheduleDates(
            new DateTime(2024, 6, 3), new DateTime(2024, 7, 5), new DateTime(2029, 6, 5), 5));
        Assert.Contains("after the start", LoanAmortizationCalculator.ValidateScheduleDates(
            new DateTime(2024, 6, 3), new DateTime(2024, 6, 3), null, 5));
        Assert.Contains("on or after the first", LoanAmortizationCalculator.ValidateScheduleDates(
            new DateTime(2024, 6, 3), null, new DateTime(2024, 6, 5), 5));
        Assert.Contains("2200", LoanAmortizationCalculator.ValidateScheduleDates(
            null, new DateTime(1800, 1, 1), null, 5));
    }

    private static LoanDriftCheck Drift(decimal stored, decimal original) =>
        LoanAmortizationCalculator.Drift(
            stored,
            original,
            new DateTime(2026, 6, 1),
            193.33m,
            6m,
            15,
            new DateTime(2026, 1, 10));
}
