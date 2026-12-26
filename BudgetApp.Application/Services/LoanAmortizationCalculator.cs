using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Services;

/// <summary>
/// Pure amortization math shared by the loan service, projections, the API, and the UI.
/// Pass an explicit as-of date so tests do not depend on the clock.
///
/// Money is rounded to cents with <see cref="MidpointRounding.AwayFromZero"/> every period,
/// so principal portions sum to the starting balance.
/// Monthly (null or "Monthly") uses APR / 100 / 12. Interest is round(balance * rate, 2).
/// DailySimple uses actual/actual simple interest: each day counts as 1/365 or 1/366 of the
/// calendar year it falls in, and a period that crosses January 1 is split. Principal is payment − interest.
/// DailySimple365 is the same daily simple interest on a fixed 365-day year: each day is 1/365, including
/// in a leap year, so no period is split at January 1.
/// DailySimpleBusinessDay is actual/actual daily simple interest (the DailySimple day count) on payment dates
/// that move forward to the next US business day (Monday to Friday, not a Federal Reserve bank holiday, see
/// <see cref="UsBankCalendar"/>). The schedule keeps the nominal payment day each month, so a shift never carries
/// into the next month. Each period accrues from the previous actual payment date, or the start date, to the
/// shifted date, and every payment row, the projection, and the next payment date use the shifted date.
/// The final payment, when payment &gt;= balance + interest, is exactly balance + interest and leaves 0.00.
/// When a maturity date is set, the payment on that date is the final payment even if it is larger
/// than the regular payment, and nothing is scheduled after it.
///
/// The next payment is the payment day strictly after as-of, and not before the contractual first
/// payment. Short months clamp to the last day, and later months return to the real payment day
/// (31 → Feb 28 → Mar 31). Payments stay on the payment day; weekends are not rolled, except for
/// DailySimpleBusinessDay, which rolls to the next US business day.
///
/// The original schedule's first payment is <c>FirstPaymentDate</c> when set. Otherwise it is the
/// first payment day at least one full month after <c>StartDate</c>. Daily first-period interest
/// accrues from the start date to that first payment. Monthly periods stay APR/12.
///
/// A lump sum is applied to principal immediately on as-of, before any future interest.
/// A lump sum greater than or equal to the balance pays the loan off on as-of.
///
/// Interest paid this year rebuilds a schedule from <c>OriginalAmount</c> at the current
/// APR and payment, and sums interest for payments dated in the as-of calendar year on or before as-of.
/// Without both fields the amount is null and the note is <see cref="InterestEstimateNeedsHistory"/>.
///
/// Balance drift compares principal (<c>LoanBalance</c>) to that original schedule's remaining
/// principal after payments dated on or before as-of. It does not compare the payoff balance.
/// The warning fires when the absolute difference is greater than $5.
/// </summary>
public static class LoanAmortizationCalculator
{
    public const int SafetyCap = 1200;
    public const decimal DriftTolerance = 5m;
    public const decimal AdjustmentTolerance = 0.01m;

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

    public static string? ValidateAccrual(decimal? accruedInterest, string? interestMethod, DateTime? balanceAsOfDate)
    {
        if (accruedInterest is < 0)
            return "Accrued interest cannot be negative.";
        if (!LoanInterestMethods.IsAllowed(interestMethod))
            return LoanInterestMethods.AllowedMessage;
        if (balanceAsOfDate is DateTime asOf && (asOf.Year < 1970 || asOf.Year > 2200))
            return "Balance as-of date must be between 1970 and 2200.";
        return null;
    }

    /// <summary>
    /// First payment must be after the start date. Maturity must be on or after the
    /// effective first payment when that date is known.
    /// </summary>
    public static string? ValidateScheduleDates(
        DateTime? startDate,
        DateTime? firstPaymentDate,
        DateTime? maturityDate,
        int paymentDay)
    {
        if (startDate is DateTime start && (start.Year < 1970 || start.Year > 2200))
            return "Start date must be between 1970 and 2200.";
        if (firstPaymentDate is DateTime first)
        {
            if (first.Year < 1970 || first.Year > 2200)
                return "First payment date must be between 1970 and 2200.";
            if (startDate is DateTime started && first.Date <= started.Date)
                return "First payment date must be after the start date.";
        }

        if (maturityDate is DateTime maturity)
        {
            if (maturity.Year < 1970 || maturity.Year > 2200)
                return "Maturity date must be between 1970 and 2200.";
            var effective = EffectiveFirstPayment(startDate, firstPaymentDate, paymentDay).Date;
            if (effective is DateTime firstDue && maturity.Date < firstDue)
                return "Maturity date must be on or after the first payment date.";
        }

        return null;
    }

    /// <summary>
    /// First payment day on or after <paramref name="startDate"/> plus one calendar month.
    /// </summary>
    public static DateTime DefaultFirstPaymentDate(DateTime startDate, int paymentDay)
    {
        var earliest = startDate.Date.AddMonths(1);
        var day = ClampPaymentDay(paymentDay);
        var thisMonth = DateOn(earliest.Year, earliest.Month, day);
        if (thisMonth >= earliest)
            return thisMonth;

        var next = earliest.AddMonths(1);
        return DateOn(next.Year, next.Month, day);
    }

    public readonly record struct FirstPaymentInfo(DateTime? Date, bool Stored);

    public static FirstPaymentInfo EffectiveFirstPayment(DateTime? startDate, DateTime? firstPaymentDate, int paymentDay)
    {
        if (firstPaymentDate is DateTime stored)
            return new FirstPaymentInfo(stored.Date, true);
        if (startDate is DateTime start)
            return new FirstPaymentInfo(DefaultFirstPaymentDate(start, paymentDay), false);
        return new FirstPaymentInfo(null, false);
    }

    /// <summary>
    /// Actual/actual year fraction. Days in each calendar year count as 1/365 or 1/366.
    /// A span that crosses January 1 is split.
    /// </summary>
    public static decimal ActualActualFraction(DateTime from, DateTime to)
    {
        var start = from.Date;
        var end = to.Date;
        if (end <= start)
            return 0m;

        decimal fraction = 0m;
        var cursor = start;
        while (cursor < end)
        {
            var yearEnd = new DateTime(cursor.Year + 1, 1, 1);
            var segmentEnd = yearEnd < end ? yearEnd : end;
            var days = (segmentEnd - cursor).Days;
            var yearLength = DateTime.IsLeapYear(cursor.Year) ? 366m : 365m;
            fraction += days / yearLength;
            cursor = segmentEnd;
        }

        return fraction;
    }

    /// <summary>
    /// Fixed 365-day year fraction. Every day is 1/365, including 29 February.
    /// </summary>
    public static decimal Actual365Fraction(DateTime from, DateTime to)
    {
        var start = from.Date;
        var end = to.Date;
        if (end <= start)
            return 0m;

        return (end - start).Days / 365m;
    }

    /// <summary>
    /// The one place a daily interest method turns a date span into a year fraction.
    /// DailySimple365 is days / 365. Every other method (DailySimple, Monthly, null) is actual/actual,
    /// which is also what payoff back-out has always used for a Monthly loan.
    /// </summary>
    public static decimal DayCountFraction(DateTime from, DateTime to, string? interestMethod) =>
        LoanInterestMethods.IsDailySimple365(interestMethod)
            ? Actual365Fraction(from, to)
            : ActualActualFraction(from, to);

    /// <summary>
    /// The date money moves for a scheduled payment day. DailySimpleBusinessDay moves a weekend or bank-holiday
    /// date forward to the next US business day. Every other method pays on the scheduled day.
    /// </summary>
    public static DateTime PaymentDateFor(DateTime scheduled, string? interestMethod) =>
        LoanInterestMethods.ShiftsToBusinessDay(interestMethod)
            ? UsBankCalendar.OnOrAfterBusinessDay(scheduled)
            : scheduled.Date;

    /// <summary>True while the actual (shifted) payment date for a scheduled day is after as-of.</summary>
    public static bool PaymentIsAhead(DateTime scheduled, DateTime asOf, string? interestMethod) =>
        PaymentDateFor(scheduled, interestMethod) > asOf.Date;

    public static LoanAmortizationResult Calculate(
        decimal balance,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf,
        decimal extraMonthly = 0m,
        decimal lumpSum = 0m,
        int? maxPayments = null,
        string? interestMethod = null,
        decimal? accruedInterest = null,
        DateTime? balanceAsOfDate = null,
        DateTime? maturityDate = null,
        DateTime? firstPaymentDate = null,
        DateTime? accrualStart = null)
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
        var maturity = maturityDate?.Date;
        if (maturity is DateTime alreadyDue && PaymentDateFor(alreadyDue, interestMethod) <= asOfDate)
        {
            return new LoanAmortizationResult
            {
                PayoffDate = null,
                NextPaymentDate = null,
                BalanceAfterLumpSum = remaining
            };
        }

        var payment = RoundCents(monthlyPayment + extraMonthly);
        var daily = LoanInterestMethods.IsDaily(interestMethod);
        var monthlyRate = annualInterestRatePercent / 100m / 12m;
        var shifts = LoanInterestMethods.ShiftsToBusinessDay(interestMethod);
        var nextDate = NextPaymentDate(asOfDate, paymentDay);
        if (shifts)
        {
            // A payment day on or before as-of can still be ahead when it moves to a later business day.
            var lastScheduled = LastPaymentDate(asOfDate, paymentDay);
            if (PaymentIsAhead(lastScheduled, asOfDate, interestMethod))
                nextDate = lastScheduled;
        }

        var contractualFirst = firstPaymentDate?.Date;
        if (contractualFirst is DateTime firstDue
            && PaymentIsAhead(firstDue, asOfDate, interestMethod)
            && nextDate < firstDue)
            nextDate = firstDue;
        if (maturity is DateTime due && nextDate > due)
            nextDate = due;

        var storedAccrual = daily && accruedInterest is decimal && balanceAsOfDate is DateTime;
        DateTime? openingFrom = null;
        if (!storedAccrual
            && accrualStart is DateTime started
            && contractualFirst is DateTime opensOn
            && asOfDate < opensOn)
        {
            openingFrom = started.Date;
        }

        if (shifts && !storedAccrual && openingFrom is null)
            openingFrom = PaymentDateFor(PreviousPaymentDate(nextDate, paymentDay), interestMethod);

        var firstInterest = PeriodInterest(
            remaining, interestMethod, monthlyRate, annualInterestRatePercent, asOfDate,
            PaymentDateFor(nextDate, interestMethod), paymentDay,
            storedAccrual ? accruedInterest : null,
            storedAccrual ? balanceAsOfDate : null,
            previousPayment: null,
            openingFrom);

        // A maturity balloon can be larger than the regular payment. Do not treat that as never paying off.
        var payingOffAtMaturity = maturity is DateTime maturityDue && nextDate == maturityDue;
        if (!payingOffAtMaturity && (payment <= 0m || payment <= firstInterest))
        {
            return new LoanAmortizationResult
            {
                NeverPaysOff = true,
                NextPaymentDate = PaymentDateFor(nextDate, interestMethod),
                BalanceAfterLumpSum = remaining
            };
        }

        var limit = maxPayments.HasValue ? Math.Min(Math.Max(maxPayments.Value, 0), SafetyCap) : SafetyCap;
        var payments = new List<LoanPayment>(Math.Min(limit, 64));
        var guard = 0;
        var interestExceedsPayment = false;
        DateTime? previousPayment = null;
        DateTime? previousScheduled = null;

        while (remaining > 0m && payments.Count < limit && guard < SafetyCap)
        {
            guard++;
            if (maturity is DateTime stop)
            {
                if (previousScheduled is DateTime prev && prev >= stop)
                    break;
                if (nextDate > stop)
                    nextDate = stop;
            }

            var paymentDate = PaymentDateFor(nextDate, interestMethod);
            var interest = previousPayment == null
                ? firstInterest
                : PeriodInterest(
                    remaining, interestMethod, monthlyRate, annualInterestRatePercent, asOfDate, paymentDate, paymentDay,
                    accrued: null, accruedAsOf: null, previousPayment);
            var onMaturity = maturity is DateTime finalDue && nextDate == finalDue;
            decimal principal;
            decimal actual;
            if (onMaturity || payment >= remaining + interest)
            {
                principal = remaining;
                actual = remaining + interest;
                remaining = 0m;
            }
            else if (interest >= payment)
            {
                interestExceedsPayment = true;
                break;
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
                PaymentDate = paymentDate,
                PaymentAmount = actual,
                InterestPortion = interest,
                PrincipalPortion = principal,
                RemainingBalance = remaining
            });

            if (onMaturity)
                break;

            previousPayment = paymentDate;
            previousScheduled = nextDate;
            nextDate = AddPaymentMonth(nextDate, paymentDay);
        }

        var hitCap = !interestExceedsPayment && remaining > 0m && (payments.Count >= SafetyCap || guard >= SafetyCap);
        var paidOff = remaining == 0m && payments.Count > 0;

        return new LoanAmortizationResult
        {
            Payments = payments,
            NeverPaysOff = hitCap || interestExceedsPayment,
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
        decimal lumpSum,
        string? interestMethod = null,
        decimal? accruedInterest = null,
        DateTime? balanceAsOfDate = null,
        DateTime? maturityDate = null,
        DateTime? firstPaymentDate = null,
        DateTime? accrualStart = null)
    {
        var baseline = Calculate(
            balance, monthlyPayment, annualInterestRatePercent, paymentDay, asOf,
            interestMethod: interestMethod, accruedInterest: accruedInterest, balanceAsOfDate: balanceAsOfDate,
            maturityDate: maturityDate, firstPaymentDate: firstPaymentDate, accrualStart: accrualStart);
        var scenario = Calculate(
            balance, monthlyPayment, annualInterestRatePercent, paymentDay, asOf, extraMonthly, lumpSum,
            interestMethod: interestMethod, accruedInterest: accruedInterest, balanceAsOfDate: balanceAsOfDate,
            maturityDate: maturityDate, firstPaymentDate: firstPaymentDate, accrualStart: accrualStart);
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
        DateTime asOf,
        string? interestMethod = null,
        DateTime? firstPaymentDate = null,
        DateTime? maturityDate = null)
    {
        if (originalAmount is null || startDate is null)
            return new LoanInterestEstimate { Note = InterestEstimateNeedsHistory };

        var schedule = OriginalSchedule(
            originalAmount.Value,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            startDate.Value,
            interestMethod,
            firstPaymentDate,
            maturityDate);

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
        DateTime asOf,
        string? interestMethod = null,
        DateTime? firstPaymentDate = null,
        DateTime? maturityDate = null)
    {
        if (originalAmount is null || startDate is null)
            return new LoanDriftCheck();

        var schedule = OriginalSchedule(
            originalAmount.Value,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            startDate.Value,
            interestMethod,
            firstPaymentDate,
            maturityDate);

        if (!schedule.PaysOff)
            return new LoanDriftCheck();

        var asOfDate = asOf.Date;
        var elapsed = schedule.Payments.Where(p => p.PaymentDate.Date <= asOfDate).ToList();
        var expected = elapsed.Count == 0 ? RoundCents(originalAmount.Value) : elapsed[^1].RemainingBalance;
        var stored = RoundCents(loanBalance);
        return new LoanDriftCheck
        {
            CanEvaluate = true,
            ExpectedBalance = expected,
            Threshold = DriftTolerance,
            IsDrift = Math.Abs(stored - expected) > DriftTolerance
        };
    }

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
        LoanAmortizationResult? remaining = null,
        string? interestMethod = null,
        decimal? accruedInterest = null,
        DateTime? balanceAsOfDate = null,
        DateTime? firstPaymentDate = null,
        DateTime? maturityDate = null)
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

        var effectiveFirst = EffectiveFirstPayment(startDate, firstPaymentDate, paymentDay).Date;
        DateTime? futureFirst = effectiveFirst is DateTime firstDue && PaymentIsAhead(firstDue, asOf, interestMethod)
            ? firstDue
            : null;
        var schedule = remaining ?? Calculate(
            loanBalance, monthlyPayment, annualInterestRatePercent, paymentDay, asOf,
            interestMethod: interestMethod, accruedInterest: accruedInterest, balanceAsOfDate: balanceAsOfDate,
            maturityDate: maturityDate, firstPaymentDate: futureFirst,
            accrualStart: futureFirst is not null ? startDate : null);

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
            var interest = LoanInterestMethods.IsDaily(interestMethod)
                ? PeriodInterest(
                    Math.Max(0, schedule.BalanceAfterLumpSum),
                    interestMethod,
                    monthlyRate: 0m,
                    annualPercent: annualInterestRatePercent,
                    asOf.Date,
                    schedule.NextPaymentDate ?? NextPaymentDate(asOf, paymentDay),
                    paymentDay,
                    accruedInterest,
                    balanceAsOfDate,
                    previousPayment: null,
                    accrualStart: futureFirst is not null ? startDate : null)
                : RoundCents(Math.Max(0, schedule.BalanceAfterLumpSum) * (annualInterestRatePercent / 100m / 12m));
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

        var drift = Drift(
            loanBalance, originalAmount, startDate, monthlyPayment, annualInterestRatePercent, paymentDay, asOf,
            interestMethod, firstPaymentDate, maturityDate);
        if (drift.IsDrift && drift.ExpectedBalance is decimal expected)
        {
            var stored = RoundCents(loanBalance);
            var gap = RoundCents(Math.Abs(stored - expected));
            var direction = stored > expected ? "higher" : "lower";
            warnings.Add(new LoanWarning
            {
                Code = LoanWarningCodes.BalanceDrift,
                Message = $"Your actual principal is {Money(gap)} {direction} than the original schedule expects ({Money(stored)} vs {Money(expected)})."
            });
        }

        return warnings;
    }

    public const string HistoryNeedsStart =
        "Past payments need an original amount and a start date.";

    public const string PastRowsAreEstimates =
        "Past rows are estimates from the original terms; future rows use the actual principal.";

    public const string LifetimeInterestNote =
        "Estimated from the original terms. Past rows are not a record of payments that posted.";

    public const string TotalLifetimeInterestExactNote =
        "Exact. No past payments, so this is the interest on the remaining schedule.";

    public const string TotalLifetimeInterestEstimatedNote =
        "The past portion is estimated from the original terms. Interest left uses the current schedule.";

    public const string TotalLifetimeInterestUnknownPastNote =
        "Past interest is unknown without an original amount and a start date, so total lifetime interest is not available. Interest left is the remaining schedule only.";

    public const string TotalLifetimeInterestDoesNotPayOffNote =
        "This loan does not pay off, so total lifetime interest is not available.";

    /// <summary>
    /// Most recent payment day on or before <paramref name="asOf"/>.
    /// </summary>
    public static DateTime LastPaymentDate(DateTime asOf, int paymentDay)
    {
        var day = ClampPaymentDay(paymentDay);
        var asOfDate = asOf.Date;
        var thisMonth = DateOn(asOfDate.Year, asOfDate.Month, day);
        if (thisMonth <= asOfDate)
            return thisMonth;

        var previous = asOfDate.AddMonths(-1);
        return DateOn(previous.Year, previous.Month, day);
    }

    public static LoanAccrual DescribeAccrual(
        decimal principal,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf,
        string? interestMethod,
        decimal? accruedInterest,
        DateTime? balanceAsOfDate,
        DateTime? startDate = null,
        DateTime? firstPaymentDate = null)
    {
        var storedPrincipal = RoundCents(principal);
        var method = LoanInterestMethods.Canonical(interestMethod);
        var daily = LoanInterestMethods.IsDaily(method);
        if (accruedInterest is decimal stored && balanceAsOfDate is DateTime storedAsOf)
        {
            var accrued = RoundCents(stored);
            return new LoanAccrual
            {
                Principal = storedPrincipal,
                AccruedInterest = accrued,
                AccruedInterestEstimated = false,
                BalanceAsOfDate = storedAsOf.Date,
                PayoffBalance = RoundCents(storedPrincipal + accrued),
                InterestMethod = method
            };
        }

        if (!daily)
        {
            return new LoanAccrual
            {
                Principal = storedPrincipal,
                AccruedInterest = 0m,
                AccruedInterestEstimated = false,
                PayoffBalance = storedPrincipal,
                InterestMethod = method
            };
        }

        var asOfDate = asOf.Date;
        var anchor = AccrualAnchor(asOfDate, paymentDay, startDate, firstPaymentDate, method);
        var fraction = DayCountFraction(anchor, asOfDate, method);
        var estimated = RoundCents(storedPrincipal * (annualInterestRatePercent / 100m) * fraction);
        return new LoanAccrual
        {
            Principal = storedPrincipal,
            AccruedInterest = estimated,
            AccruedInterestEstimated = true,
            BalanceAsOfDate = asOfDate,
            PayoffBalance = RoundCents(storedPrincipal + estimated),
            InterestMethod = method
        };
    }

    /// <summary>
    /// Backs principal out of a payoff balance using simple interest since the last payment day
    /// (or the start date, when as-of is still before the first payment).
    /// DailySimple365 counts days / 365. Every other method counts actual/actual.
    /// APR 0 leaves principal equal to the payoff. Used for every interest method.
    /// </summary>
    public static (decimal Principal, decimal Accrued) PrincipalFromPayoff(
        decimal payoffBalance,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf,
        DateTime? startDate = null,
        DateTime? firstPaymentDate = null,
        string? interestMethod = null)
    {
        var payoff = RoundCents(payoffBalance);
        if (payoff < 0)
            payoff = 0;
        if (annualInterestRatePercent <= 0m)
            return (payoff, 0m);

        var fraction = DayCountFraction(AccrualAnchor(asOf, paymentDay, startDate, firstPaymentDate, interestMethod), asOf.Date, interestMethod);
        var factor = 1m + (annualInterestRatePercent / 100m) * fraction;
        var principal = RoundCents(payoff / factor);
        var accrued = RoundCents(payoff - principal);
        return (principal, accrued);
    }

    /// <summary>
    /// Date interest has been accruing toward as-of. Before the first payment that is the start date.
    /// Afterward it is the most recent payment day on or before as-of. For DailySimpleBusinessDay that is the most
    /// recent actual (shifted) payment date on or before as-of, so a payment still waiting on its business day
    /// is not counted yet.
    /// </summary>
    public static DateTime AccrualAnchor(
        DateTime asOf,
        int paymentDay,
        DateTime? startDate,
        DateTime? firstPaymentDate,
        string? interestMethod = null)
    {
        var asOfDate = asOf.Date;
        var first = EffectiveFirstPayment(startDate, firstPaymentDate, paymentDay).Date;
        if (first is DateTime firstDue && PaymentIsAhead(firstDue, asOfDate, interestMethod) && startDate is DateTime started)
            return started.Date;

        var last = LastPaymentDate(asOfDate, paymentDay);
        var actual = PaymentDateFor(last, interestMethod);
        return actual <= asOfDate
            ? actual
            : PaymentDateFor(PreviousPaymentDate(last, paymentDay), interestMethod);
    }

    public static string FormatBalances(decimal principal, decimal accrued, bool estimated, decimal payoff) =>
        FormatBalances(new LoanAccrual
        {
            Principal = principal,
            AccruedInterest = accrued,
            AccruedInterestEstimated = estimated,
            PayoffBalance = payoff
        });

    public static string FormatBalances(LoanAccrual accrual)
    {
        var accrued = accrual.AccruedInterestEstimated
            ? $"{accrual.AccruedInterest:C} est."
            : accrual.AccruedInterest.ToString("C");
        return $"Principal {accrual.Principal:C} · Accrued interest {accrued} · Payoff balance {accrual.PayoffBalance:C}";
    }

    public static LoanHistorySchedule BuildHistory(
        decimal principal,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime asOf,
        decimal? originalAmount,
        DateTime? startDate,
        string? interestMethod = null,
        decimal? accruedInterest = null,
        DateTime? balanceAsOfDate = null,
        bool includePast = true,
        DateTime? firstPaymentDate = null,
        DateTime? maturityDate = null)
    {
        var asOfDate = asOf.Date;
        var effectiveFirst = EffectiveFirstPayment(startDate, firstPaymentDate, paymentDay).Date;
        DateTime? futureFirst = effectiveFirst is DateTime firstDue && PaymentIsAhead(firstDue, asOfDate, interestMethod)
            ? firstDue
            : null;
        var remaining = Calculate(
            principal,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            asOfDate,
            interestMethod: interestMethod,
            accruedInterest: accruedInterest,
            balanceAsOfDate: balanceAsOfDate,
            maturityDate: maturityDate,
            firstPaymentDate: futureFirst,
            accrualStart: futureFirst is not null ? startDate : null);

        var future = remaining.Payments.Select((payment, index) => CopyPayment(payment, isPast: false, isNext: index == 0)).ToList();
        remaining = new LoanAmortizationResult
        {
            Payments = future,
            NeverPaysOff = remaining.NeverPaysOff,
            HitSafetyCap = remaining.HitSafetyCap,
            PaidOffImmediately = remaining.PaidOffImmediately,
            PayoffDate = remaining.PayoffDate,
            NextPaymentDate = remaining.NextPaymentDate,
            PaymentCount = remaining.PaymentCount,
            TotalInterest = remaining.TotalInterest,
            TotalPaid = remaining.TotalPaid,
            BalanceAfterLumpSum = remaining.BalanceAfterLumpSum
        };

        if (originalAmount is null || startDate is null)
        {
            // A first payment still ahead of as-of means nothing has been paid, even without both original terms.
            var noPaymentDueYet = effectiveFirst is DateTime due && PaymentIsAhead(due, asOfDate, interestMethod);
            var totalWhenTermsAreMissing = DescribeTotalLifetimeInterest(
                noPaymentDueYet ? 0m : null,
                remaining.TotalInterest,
                pastInterestKnown: noPaymentDueYet,
                pastPaymentsElapsed: false);
            return new LoanHistorySchedule
            {
                Remaining = remaining,
                ActualPrincipal = RoundCents(principal),
                Note = HistoryNeedsStart,
                TotalLifetimeInterest = totalWhenTermsAreMissing.Amount,
                TotalLifetimeInterestNote = totalWhenTermsAreMissing.Note
            };
        }

        var original = OriginalSchedule(
            originalAmount.Value,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            startDate.Value,
            interestMethod,
            firstPaymentDate,
            maturityDate);
        var elapsed = original.Payments.Where(payment => payment.PaymentDate.Date <= asOfDate).ToList();
        var expected = elapsed.Count == 0
            ? RoundCents(originalAmount.Value)
            : elapsed[^1].RemainingBalance;
        var actual = RoundCents(principal);
        var difference = RoundCents(actual - expected);
        decimal? adjustment = Math.Abs(difference) > AdjustmentTolerance ? difference : null;
        var past = includePast
            ? elapsed.Select(payment => CopyPayment(payment, isPast: true, isNext: false)).ToList()
            : new List<LoanPayment>();
        if (adjustment is decimal applied && past.Count > 0)
        {
            var last = past[^1];
            last.RemainingBalance = actual;
            last.BalanceAdjustment = applied;
        }

        var lifetime = elapsed.Count == 0 ? 0m : elapsed.Sum(payment => payment.InterestPortion);
        var totalLifetime = DescribeTotalLifetimeInterest(
            lifetime,
            remaining.TotalInterest,
            pastInterestKnown: true,
            pastPaymentsElapsed: elapsed.Count > 0);

        return new LoanHistorySchedule
        {
            PastPayments = past,
            Remaining = remaining,
            OriginalScheduleExpectedPrincipal = expected,
            ActualPrincipal = actual,
            Difference = difference,
            AdjustmentApplied = adjustment,
            Note = HistoryNote(expected, actual, difference, adjustment),
            LifetimeInterestPaidEstimate = lifetime,
            LifetimeInterestPaidNote = LifetimeInterestNote,
            TotalLifetimeInterest = totalLifetime.Amount,
            TotalLifetimeInterestNote = totalLifetime.Note
        };
    }

    /// <summary>
    /// Paid interest plus interest still due. A null paid estimate means the past is unknown,
    /// which is not the same as zero past payments.
    /// </summary>
    private static LoanInterestEstimate DescribeTotalLifetimeInterest(
        decimal? lifetimeInterestPaidEstimate,
        decimal? totalInterestLeft,
        bool pastInterestKnown,
        bool pastPaymentsElapsed)
    {
        if (totalInterestLeft is not decimal left)
        {
            return new LoanInterestEstimate
            {
                Amount = null,
                Note = TotalLifetimeInterestDoesNotPayOffNote
            };
        }

        if (!pastInterestKnown || lifetimeInterestPaidEstimate is null)
        {
            return new LoanInterestEstimate
            {
                Amount = null,
                Note = TotalLifetimeInterestUnknownPastNote
            };
        }

        return new LoanInterestEstimate
        {
            Amount = RoundCents(lifetimeInterestPaidEstimate.Value + left),
            Note = pastPaymentsElapsed
                ? TotalLifetimeInterestEstimatedNote
                : TotalLifetimeInterestExactNote
        };
    }

    /// <summary>
    /// Category names that hold loan payments, in preference order. Analysis and projections both read this list.
    /// </summary>
    public static readonly IReadOnlyList<string> LoanCategoryNames = new[] { "Loan Repayment", "Loan", "Loans", "Debt" };

    /// <summary>
    /// Category for projected loan payments. Prefers an active category named Loan Repayment, Loan, Loans, or Debt.
    /// Otherwise Uncategorized. Otherwise 0. Never hardcodes 1. Projected rows are not saved.
    /// </summary>
    public static int ResolveCategoryId(IEnumerable<Category> categories)
    {
        var list = categories as IList<Category> ?? categories.ToList();
        foreach (var name in LoanCategoryNames)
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

    /// <summary>The scheduled payment day one month before <paramref name="current"/>.</summary>
    public static DateTime PreviousPaymentDate(DateTime current, int paymentDay)
    {
        var previous = current.AddMonths(-1);
        return DateOn(previous.Year, previous.Month, ClampPaymentDay(paymentDay));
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

    private static LoanAmortizationResult OriginalSchedule(
        decimal originalAmount,
        decimal monthlyPayment,
        decimal annualInterestRatePercent,
        int paymentDay,
        DateTime startDate,
        string? interestMethod,
        DateTime? firstPaymentDate = null,
        DateTime? maturityDate = null)
    {
        var start = startDate.Date;
        var effective = EffectiveFirstPayment(start, firstPaymentDate, paymentDay).Date;
        return Calculate(
            originalAmount,
            monthlyPayment,
            annualInterestRatePercent,
            paymentDay,
            start,
            interestMethod: interestMethod,
            maturityDate: maturityDate,
            firstPaymentDate: effective,
            accrualStart: start);
    }

    private static decimal PeriodInterest(
        decimal principal,
        string? interestMethod,
        decimal monthlyRate,
        decimal annualPercent,
        DateTime asOf,
        DateTime paymentDate,
        int paymentDay,
        decimal? accrued,
        DateTime? accruedAsOf,
        DateTime? previousPayment,
        DateTime? accrualStart = null)
    {
        if (!LoanInterestMethods.IsDaily(interestMethod))
            return RoundCents(principal * monthlyRate);

        if (previousPayment is DateTime previous)
            return InterestForSpan(principal, annualPercent, previous, paymentDate, interestMethod);

        if (accrued is decimal stored && accruedAsOf is DateTime from)
            return RoundCents(stored + principal * (annualPercent / 100m) * DayCountFraction(from, paymentDate, interestMethod));

        if (accrualStart is DateTime started)
            return InterestForSpan(principal, annualPercent, started, paymentDate, interestMethod);

        return InterestForSpan(principal, annualPercent, LastPaymentDate(asOf, paymentDay), paymentDate, interestMethod);
    }

    private static decimal InterestForSpan(
        decimal principal, decimal annualPercent, DateTime from, DateTime to, string? interestMethod) =>
        RoundCents(principal * (annualPercent / 100m) * DayCountFraction(from, to, interestMethod));

    private static LoanPayment CopyPayment(LoanPayment payment, bool isPast, bool isNext) => new()
    {
        PaymentNumber = payment.PaymentNumber,
        PaymentDate = payment.PaymentDate,
        PaymentAmount = payment.PaymentAmount,
        InterestPortion = payment.InterestPortion,
        PrincipalPortion = payment.PrincipalPortion,
        RemainingBalance = payment.RemainingBalance,
        BalanceAdjustment = payment.BalanceAdjustment,
        IsPast = isPast,
        IsNext = isNext
    };

    private static string HistoryNote(decimal expected, decimal actual, decimal difference, decimal? adjustment)
    {
        if (adjustment is null)
            return $"The original terms reproduce the actual principal. {PastRowsAreEstimates}";

        return $"Past rows are estimates from the original terms. An adjustment of {Money(Math.Abs(adjustment.Value))} was applied to match the actual principal of {Money(actual)} (the original schedule expected {Money(expected)}). Future rows use the actual principal.";
    }

    private static string Money(decimal value) =>
        value.ToString("$#,##0.00", System.Globalization.CultureInfo.InvariantCulture);

    private static int ClampPaymentDay(int paymentDay) => Math.Clamp(paymentDay, 1, 31);

    private static DateTime DateOn(int year, int month, int paymentDay)
    {
        var day = Math.Min(paymentDay, DateTime.DaysInMonth(year, month));
        return new DateTime(year, month, day);
    }

    public static bool CategoryNameIs(Category category, string name) =>
        string.Equals(category.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);

    private static bool NameIs(Category category, string name) => CategoryNameIs(category, name);
}
