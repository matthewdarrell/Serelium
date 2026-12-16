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
        var included = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 193.33m, 6m, 15, new DateTime(2026, 1, 20));
        Assert.Equal(50.00m, included.Amount);
        Assert.Equal(LoanAmortizationCalculator.InterestEstimateNote, included.Note);

        var onTheDay = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 193.33m, 6m, 15, new DateTime(2026, 1, 15));
        Assert.Equal(50.00m, onTheDay.Amount);

        var before = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            10000m, new DateTime(2026, 1, 1), 193.33m, 6m, 15, new DateTime(2026, 1, 14));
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
    public void Drift_UsesTheGreaterOfFiftyDollarsAndTwoPercent()
    {
        var insidePercent = Drift(stored: 10200m, original: 10000m);
        var outsidePercent = Drift(stored: 10200.01m, original: 10000m);
        Assert.False(insidePercent.IsDrift);
        Assert.Equal(200m, insidePercent.Threshold);
        Assert.True(outsidePercent.IsDrift);

        var insideFloor = Drift(stored: 1050m, original: 1000m);
        var outsideFloor = Drift(stored: 1050.01m, original: 1000m);
        Assert.False(insideFloor.IsDrift);
        Assert.Equal(50m, insideFloor.Threshold);
        Assert.True(outsideFloor.IsDrift);

        var below = Drift(stored: 9799.99m, original: 10000m);
        Assert.True(below.IsDrift);
        Assert.Equal(10000m, below.ExpectedBalance);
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
        Assert.Contains(drift, w => w.Code == LoanWarningCodes.BalanceDrift && w.Message.Contains("10200.01") && w.Message.Contains("10000.00"));
        Assert.DoesNotContain(drift, w => w.Code == LoanWarningCodes.MissingPaymentAccount);
    }

    [Fact]
    public void ResolveCategoryId_PrefersLoanThenUncategorizedThenZero()
    {
        var categories = new List<Category>
        {
            new() { Id = 1, Name = "Groceries", IsActive = true },
            new() { Id = 2, Name = "Debt", IsActive = false },
            new() { Id = 3, Name = "Loan", IsActive = true }
        };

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

    private static readonly DateTime SoFiAsOf = new(2026, 12, 15);
    private const decimal SoFiPrincipal = 43001.19m;
    private const decimal SoFiPayment = 1291.99m;
    private const decimal SoFiApr = 13.58m;

    [Fact]
    public void DailySimple_SoFiNextPayment_SplitsInterestAndPrincipal()
    {
        var result = LoanAmortizationCalculator.Calculate(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            interestMethod: LoanInterestMethods.DailySimple);

        var next = Assert.Single(result.Payments, payment => payment.PaymentNumber == 1);
        Assert.Equal(new DateTime(2027, 1, 5), next.PaymentDate);
        Assert.Equal(495.96m, next.InterestPortion);
        Assert.Equal(796.03m, next.PrincipalPortion);
        Assert.Equal(SoFiPayment, next.PaymentAmount);
        Assert.Equal(SoFiPrincipal, result.Payments.Sum(payment => payment.PrincipalPortion));
        Assert.Equal(0m, result.Payments[^1].RemainingBalance);
        Assert.Equal(result.Payments[^1].PrincipalPortion + result.Payments[^1].InterestPortion, result.Payments[^1].PaymentAmount);
        Assert.True(result.PaysOff);
        Assert.Equal(new DateTime(2030, 7, 5), result.PayoffDate);
        Assert.Equal(43, result.PaymentCount);
        Assert.Equal(11274.70m, result.TotalInterest);

        var withAccrued = LoanAmortizationCalculator.Calculate(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: 159.99m,
            balanceAsOfDate: SoFiAsOf);
        Assert.Equal(result.PayoffDate, withAccrued.PayoffDate);
        Assert.Equal(result.PaymentCount, withAccrued.PaymentCount);
        Assert.Equal(result.TotalInterest, withAccrued.TotalInterest);
        Assert.Equal(495.96m, withAccrued.Payments[0].InterestPortion);
        Assert.Equal(796.03m, withAccrued.Payments[0].PrincipalPortion);
    }

    [Fact]
    public void DailySimple_BacksPrincipalOutOfPayoff_AndEstimatesAccrued()
    {
        var (principal, accrued) = LoanAmortizationCalculator.PrincipalFromPayoff(43161.18m, SoFiApr, 5, SoFiAsOf);
        Assert.Equal(43001.19m, principal);
        Assert.Equal(159.99m, accrued);

        var estimated = LoanAmortizationCalculator.DescribeAccrual(
            SoFiPrincipal, SoFiApr, 5, SoFiAsOf, LoanInterestMethods.DailySimple, null, null);
        Assert.True(estimated.AccruedInterestEstimated);
        Assert.Equal(159.99m, estimated.AccruedInterest);
        Assert.Equal(43161.18m, estimated.PayoffBalance);

        var monthly = LoanAmortizationCalculator.DescribeAccrual(1000m, 6m, 15, SoFiAsOf, null, null, null);
        Assert.False(monthly.AccruedInterestEstimated);
        Assert.Equal(0m, monthly.AccruedInterest);
        Assert.Equal(1000m, monthly.PayoffBalance);

        var zero = LoanAmortizationCalculator.PrincipalFromPayoff(500m, 0m, 5, SoFiAsOf);
        Assert.Equal(500m, zero.Principal);
        Assert.Equal(0m, zero.Accrued);
    }

    [Fact]
    public void DailySimple_StoredAccrual_MatchesLastPaymentInterest_WhenConsistent()
    {
        var fromLastPayment = LoanAmortizationCalculator.Calculate(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            interestMethod: LoanInterestMethods.DailySimple);

        var exactAccrued = SoFiPrincipal * SoFiApr / 100m / 365m * 10m;
        var fromStoredExact = LoanAmortizationCalculator.Calculate(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: exactAccrued,
            balanceAsOfDate: SoFiAsOf);

        var fromRounded = LoanAmortizationCalculator.Calculate(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: 159.99m,
            balanceAsOfDate: SoFiAsOf);

        Assert.Equal(fromLastPayment.Payments[0].InterestPortion, fromStoredExact.Payments[0].InterestPortion);
        Assert.Equal(495.96m, fromRounded.Payments[0].InterestPortion);
        Assert.Equal(495.96m, fromLastPayment.Payments[0].InterestPortion);
    }

    [Fact]
    public void DailySimple_History_PastRowsStartAfterTheStartDate()
    {
        var history = LoanAmortizationCalculator.BuildHistory(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            56000m, new DateTime(2025, 6, 3),
            LoanInterestMethods.DailySimple,
            159.99m, SoFiAsOf);

        Assert.Equal(new DateTime(2025, 6, 5), history.PastPayments[0].PaymentDate);
        Assert.All(history.PastPayments, payment => Assert.True(payment.IsPast));
        Assert.Equal(new DateTime(2026, 12, 5), history.PastPayments[^1].PaymentDate);
        Assert.Equal(19, history.PastPayments.Count);
        Assert.True(history.Remaining.Payments[0].IsNext);
        Assert.DoesNotContain(history.Remaining.Payments.Skip(1), payment => payment.IsNext);
        Assert.Equal(SoFiPrincipal, history.ActualPrincipal);
        Assert.Equal(41419.37m, history.OriginalScheduleExpectedPrincipal);
        Assert.Equal(1581.82m, history.Difference);
        Assert.Contains("Original schedule expected $41,419.37", history.Note);
        Assert.Contains("actual principal is $43,001.19", history.Note);
        Assert.Contains("$1,581.82 more", history.Note);
        Assert.Contains("Past rows are estimates", history.Note);
        Assert.Equal(history.PastPayments.Sum(payment => payment.InterestPortion), history.LifetimeInterestPaidEstimate);

        var omitted = LoanAmortizationCalculator.BuildHistory(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            56000m, new DateTime(2025, 6, 3),
            LoanInterestMethods.DailySimple, 159.99m, SoFiAsOf, includePast: false);
        Assert.Empty(omitted.PastPayments);
        Assert.Equal(history.LifetimeInterestPaidEstimate, omitted.LifetimeInterestPaidEstimate);
        Assert.Equal(history.OriginalScheduleExpectedPrincipal, omitted.OriginalScheduleExpectedPrincipal);

        var missing = LoanAmortizationCalculator.BuildHistory(
            SoFiPrincipal, SoFiPayment, SoFiApr, 5, SoFiAsOf, null, null, LoanInterestMethods.DailySimple);
        Assert.Empty(missing.PastPayments);
        Assert.Equal(LoanAmortizationCalculator.HistoryNeedsStart, missing.Note);
        Assert.Null(missing.LifetimeInterestPaidEstimate);
    }

    [Fact]
    public void Drift_ComparesPrincipal_NotPayoff()
    {
        var history = LoanAmortizationCalculator.BuildHistory(
            0m, SoFiPayment, SoFiApr, 5, SoFiAsOf,
            56000m, new DateTime(2025, 6, 3), LoanInterestMethods.DailySimple);
        var expected = history.OriginalScheduleExpectedPrincipal!.Value;
        var onSchedule = LoanAmortizationCalculator.Drift(
            expected, 56000m, new DateTime(2025, 6, 3), SoFiPayment, SoFiApr, 5, SoFiAsOf,
            LoanInterestMethods.DailySimple);
        Assert.True(onSchedule.CanEvaluate);
        Assert.False(onSchedule.IsDrift);
        Assert.Equal(expected, onSchedule.ExpectedBalance);

        var payoffWouldDiffer = expected + 159.99m;
        var stillPrincipal = LoanAmortizationCalculator.Drift(
            expected, 56000m, new DateTime(2025, 6, 3), SoFiPayment, SoFiApr, 5, SoFiAsOf,
            LoanInterestMethods.DailySimple);
        Assert.False(stillPrincipal.IsDrift);
        Assert.NotEqual(payoffWouldDiffer, stillPrincipal.ExpectedBalance);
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
