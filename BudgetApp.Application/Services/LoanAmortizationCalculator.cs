using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Services;

/// <summary>
/// Pure amortization math shared by the loan service, projections, the API, and the UI.
/// Pass an explicit as-of date so tests do not depend on the clock.
///
/// Money is rounded to cents with <see cref="MidpointRounding.AwayFromZero"/> every period,
/// so principal portions sum to the starting balance.
/// Monthly rate is APR / 100 / 12. Interest is round(balance * rate, 2). Principal is
/// payment − interest. The final payment, when payment &gt;= balance + interest, is exactly
/// balance + interest and leaves 0.00.
///
/// The next payment is the payment day strictly after as-of. Short months clamp to the last
/// day, and later months return to the real payment day (31 → Feb 28 → Mar 31).
///
/// A lump sum is applied to principal immediately on as-of, before any future interest.
/// A lump sum greater than or equal to the balance pays the loan off on as-of.
///
/// Interest paid this year rebuilds a schedule from <c>OriginalAmount</c> at the current
/// APR and payment, starting at the first payment strictly after <c>StartDate</c>, and sums
/// interest for payments dated in the as-of calendar year on or before as-of. Without both
/// fields the amount is null and the note is <see cref="InterestEstimateNeedsHistory"/>.
///
/// Balance drift compares <c>LoanBalance</c> to that original schedule's remaining balance
/// after payments dated on or before as-of. The warning fires when the absolute difference
/// is greater than max($50, 2% of the expected balance).
/// </summary>
public static class LoanAmortizationCalculator
{
    public const int SafetyCap = 1200;
    public const decimal DriftAbsoluteFloor = 50m;
    public const decimal DriftPercentOfExpected = 0.02m;

    public const string InterestEstimateNote =
        "Estimated, based on the original amount, start date and current rate";

    public const string InterestEstimateNeedsHistory = "needs original amount and start date";

    public const string LumpSumConvention =
        "The lump sum is applied to principal immediately on the as-of date, before the next payment's interest. A lump sum at least as large as the balance pays the loan off on that date.";

    /// <summary>
    /// Shown when APR is 0. Zero is a valid rate; the message tells the user the figures assume no interest.
    /// </summary>
    public const string InterestRateMissingMessage =
        "APR is 0%. If the real rate is unknown, enter it; interest and payoff figures assume no interest.";

    /// <summary>
    /// Checks the fields the loan edit forms collect. Returns a message when a value should not be saved.
    /// </summary>
    public static string? ValidateLoanFields(
        decimal loanBalance,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        decimal? originalAmount,
        int? paymentAccountId,
        int loanId)
    {
        if (loanBalance < 0)
            return "Loan balance cannot be negative.";
        if (monthlyPayment < 0)
            return "Monthly payment cannot be negative.";
        if (annualInterestRatePercent < 0 || annualInterestRatePercent > 999.99m)
            return "Interest rate must be between 0 and 999.99.";
        if (paymentDay < 1 || paymentDay > 31)
            return "Payment day must be between 1 and 31.";
        if (originalAmount is < 0)
            return "Original amount cannot be negative.";
        if (loanId > 0 && paymentAccountId == loanId)
            return "A loan cannot pay itself.";
        return null;
    }

    public static LoanAmortizationResult Calculate(
        decimal balance,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf,
        decimal extraMonthly = 0m,
        decimal lumpSum = 0m,
        int? maxPayments = null)
    {
        if (extraMonthly < 0)
            throw new ArgumentOutOfRangeException(nameof(extraMonthly), "extraMonthly cannot be negative.");
        if (lumpSum < 0)
            throw new ArgumentOutOfRangeException(nameof(lumpSum), "lumpSum cannot be negative.");

        var asOfDate = asOf.Date;
        var remaining = RoundCents(balance);
        if (remaining < 0)
            remaining = 0;

        var lump = RoundCents(lumpSum);
        if (lump >= remaining)
        {
            return new LoanAmortizationResult
            {
                PaidOffImmediately = true,
                PayoffDate = asOfDate,
                PaymentCount = 0,
                TotalInterest = 0m,
                TotalPaid = 0m,
                BalanceAfterLumpSum = 0m,
                NextPaymentDate = null
            };
        }

        remaining -= lump;
        var payment = RoundCents(monthlyPayment + extraMonthly);
        var monthlyRate = annualInterestRatePercent / 100m / 12m;
        var nextDate = NextPaymentDate(asOfDate, paymentDay);
        var firstInterest = RoundCents(remaining * monthlyRate);

        if (payment <= 0m || payment <= firstInterest)
        {
            return new LoanAmortizationResult
            {
                NeverPaysOff = true,
                NextPaymentDate = nextDate,
                BalanceAfterLumpSum = remaining
            };
        }

        var limit = maxPayments.HasValue ? Math.Min(Math.Max(maxPayments.Value, 0), SafetyCap) : SafetyCap;
        var payments = new List<LoanPayment>(Math.Min(limit, 64));
        var guard = 0;

        while (remaining > 0m && payments.Count < limit && guard < SafetyCap)
        {
            guard++;
            var interest = RoundCents(remaining * monthlyRate);
            decimal principal;
            decimal actual;
            if (payment >= remaining + interest)
            {
                principal = remaining;
                actual = remaining + interest;
                remaining = 0m;
            }
            else
            {
                principal = payment - interest;
                actual = payment;
                remaining = RoundCents(remaining - principal);
            }

            payments.Add(new LoanPayment
            {
                PaymentNumber = payments.Count + 1,
                PaymentDate = nextDate,
                PaymentAmount = actual,
                InterestPortion = interest,
                PrincipalPortion = principal,
                RemainingBalance = remaining
            });

            nextDate = AddPaymentMonth(nextDate, paymentDay);
        }

        var hitCap = remaining > 0m && (payments.Count >= SafetyCap || guard >= SafetyCap);
        var paidOff = remaining == 0m && payments.Count > 0;

        return new LoanAmortizationResult
        {
            Payments = payments,
            NeverPaysOff = hitCap,
            HitSafetyCap = hitCap,
            PayoffDate = paidOff ? payments[^1].PaymentDate : null,
            NextPaymentDate = payments.Count > 0 ? payments[0].PaymentDate : NextPaymentDate(asOfDate, paymentDay),
            PaymentCount = paidOff ? payments.Count : null,
            TotalInterest = paidOff ? payments.Sum(p => p.InterestPortion) : null,
            TotalPaid = paidOff ? payments.Sum(p => p.PaymentAmount) : null,
            BalanceAfterLumpSum = RoundCents(balance) - lump
        };
    }

    public static LoanWhatIfResult Compare(
        decimal balance,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf,
        decimal extraMonthly,
        decimal lumpSum)
    {
        var baseline = Calculate(balance, monthlyPayment, annualInterestRatePercent, paymentDay, asOf);
        var scenario = Calculate(balance, monthlyPayment, annualInterestRatePercent, paymentDay, asOf, extraMonthly, lumpSum);
        decimal? interestSaved = null;
        int? paymentsSaved = null;
        if (baseline.PaysOff && scenario.PaysOff)
        {
            interestSaved = (baseline.TotalInterest ?? 0m) - (scenario.TotalInterest ?? 0m);
            paymentsSaved = (baseline.PaymentCount ?? 0) - (scenario.PaymentCount ?? 0);
        }

        return new LoanWhatIfResult
        {
            Baseline = ToScenario(baseline),
            Scenario = ToScenario(scenario),
            InterestSaved = interestSaved,
            PaymentsSaved = paymentsSaved
        };
    }

    public static LoanInterestEstimate EstimateInterestPaidThisYear(
        decimal? originalAmount,
        DateTime? startDate,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf)
    {
        if (originalAmount is null || startDate is null)
            return new LoanInterestEstimate { Note = InterestEstimateNeedsHistory };

        var schedule = Calculate(
            originalAmount.Value,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            startDate.Value);

        if (!schedule.PaysOff)
        {
            return new LoanInterestEstimate
            {
                Note = "original schedule does not pay off at the current payment and rate"
            };
        }

        var asOfDate = asOf.Date;
        var sum = schedule.Payments
            .Where(p => p.PaymentDate.Year == asOfDate.Year && p.PaymentDate.Date <= asOfDate)
            .Sum(p => p.InterestPortion);

        return new LoanInterestEstimate
        {
            Amount = sum,
            Note = InterestEstimateNote
        };
    }

    public static LoanDriftCheck Drift(
        decimal loanBalance,
        decimal? originalAmount,
        DateTime? startDate,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf)
    {
        if (originalAmount is null || startDate is null)
            return new LoanDriftCheck();

        var schedule = Calculate(
            originalAmount.Value,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            startDate.Value);

        if (!schedule.PaysOff)
            return new LoanDriftCheck();

        var asOfDate = asOf.Date;
        var elapsed = schedule.Payments.Where(p => p.PaymentDate.Date <= asOfDate).ToList();
        var expected = elapsed.Count == 0 ? RoundCents(originalAmount.Value) : elapsed[^1].RemainingBalance;
        var threshold = DriftThreshold(expected);
        var stored = RoundCents(loanBalance);
        return new LoanDriftCheck
        {
            CanEvaluate = true,
            ExpectedBalance = expected,
            Threshold = threshold,
            IsDrift = Math.Abs(stored - expected) > threshold
        };
    }

    public static decimal DriftThreshold(decimal expectedBalance) =>
        Math.Max(DriftAbsoluteFloor, RoundCents(Math.Abs(expectedBalance) * DriftPercentOfExpected));

    public static (decimal? PrincipalPaid, decimal? PercentPaidOff) PaidOffProgress(
        decimal loanBalance,
        decimal? originalAmount)
    {
        if (originalAmount is not decimal original)
            return (null, null);

        var paid = original - loanBalance;
        if (paid < 0)
            paid = 0;
        paid = RoundCents(paid);

        decimal percent;
        if (original > 0)
        {
            percent = decimal.Round(paid / original * 100m, 1, MidpointRounding.AwayFromZero);
            if (percent < 0)
                percent = 0;
            if (percent > 100)
                percent = 100;
        }
        else
        {
            percent = loanBalance <= 0 ? 100m : 0m;
        }

        return (paid, percent);
    }

    public static IReadOnlyList<LoanWarning> BuildWarnings(
        decimal loanBalance,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        int? paymentAccountId,
        decimal? originalAmount,
        DateTime? startDate,
        DateTime asOf,
        LoanAmortizationResult? remaining = null)
    {
        var warnings = new List<LoanWarning>();
        if (annualInterestRatePercent == 0m)
        {
            warnings.Add(new LoanWarning
            {
                Code = LoanWarningCodes.InterestRateMissing,
                Message = InterestRateMissingMessage
            });
        }

        var schedule = remaining ?? Calculate(loanBalance, monthlyPayment, annualInterestRatePercent, paymentDay, asOf);

        if (schedule.HitSafetyCap)
        {
            warnings.Add(new LoanWarning
            {
                Code = LoanWarningCodes.SafetyCapReached,
                Message = $"The schedule hit the {SafetyCap}-payment safety cap (100 years) before the balance reached zero."
            });
        }
        else if (schedule.NeverPaysOff)
        {
            var interest = RoundCents(Math.Max(0, schedule.BalanceAfterLumpSum) * (annualInterestRatePercent / 100m / 12m));
            warnings.Add(new LoanWarning
            {
                Code = LoanWarningCodes.PaymentDoesNotCoverInterest,
                Message = $"The monthly payment ({RoundCents(monthlyPayment):0.00}) does not cover interest ({interest:0.00}) at the current balance, so this loan never pays off."
            });
        }

        if (paymentAccountId is null)
        {
            warnings.Add(new LoanWarning
            {
                Code = LoanWarningCodes.MissingPaymentAccount,
                Message = "No paying account is set, so forecasts will not debit a checking or card account for this loan."
            });
        }

        var drift = Drift(loanBalance, originalAmount, startDate, monthlyPayment, annualInterestRatePercent, paymentDay, asOf);
        if (drift.IsDrift && drift.ExpectedBalance is decimal expected && drift.Threshold is decimal threshold)
        {
            warnings.Add(new LoanWarning
            {
                Code = LoanWarningCodes.BalanceDrift,
                Message = $"Stored loan balance {RoundCents(loanBalance):0.00} differs from the expected balance {expected:0.00} by more than {threshold:0.00} (the greater of {DriftAbsoluteFloor:0.00} and 2% of the expected balance)."
            });
        }

        return warnings;
    }

    /// <summary>
    /// Category for projected loan payments. Prefers an active category named Loan, Loans, or Debt.
    /// Otherwise Uncategorized. Otherwise 0. Never hardcodes 1. Projected rows are not saved.
    /// </summary>
    public static int ResolveCategoryId(IEnumerable<Category> categories)
    {
        var list = categories as IList<Category> ?? categories.ToList();
        foreach (var name in new[] { "Loan", "Loans", "Debt" })
        {
            var match = list.FirstOrDefault(c => c.IsActive && NameIs(c, name))
                ?? list.FirstOrDefault(c => NameIs(c, name));
            if (match != null)
                return match.Id;
        }

        var uncategorized = list.FirstOrDefault(c => c.IsActive && NameIs(c, "Uncategorized"))
            ?? list.FirstOrDefault(c => NameIs(c, "Uncategorized"));
        return uncategorized?.Id ?? 0;
    }

    public static DateTime NextPaymentDate(DateTime asOf, int paymentDay)
    {
        var day = ClampPaymentDay(paymentDay);
        var asOfDate = asOf.Date;
        var thisMonth = DateOn(asOfDate.Year, asOfDate.Month, day);
        if (thisMonth > asOfDate)
            return thisMonth;

        var next = asOfDate.AddMonths(1);
        return DateOn(next.Year, next.Month, day);
    }

    public static DateTime AddPaymentMonth(DateTime current, int paymentDay)
    {
        var next = current.AddMonths(1);
        return DateOn(next.Year, next.Month, ClampPaymentDay(paymentDay));
    }

    public static decimal RoundCents(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static LoanScenarioTotals ToScenario(LoanAmortizationResult result) => new()
    {
        PayoffDate = result.PayoffDate,
        Payments = result.PaymentCount,
        TotalInterest = result.TotalInterest,
        PaysOff = result.PaysOff
    };

    private static int ClampPaymentDay(int paymentDay) => Math.Clamp(paymentDay, 1, 31);

    private static DateTime DateOn(int year, int month, int paymentDay)
    {
        var day = Math.Min(paymentDay, DateTime.DaysInMonth(year, month));
        return new DateTime(year, month, day);
    }

    private static bool NameIs(Category category, string name) =>
        string.Equals(category.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);
}
