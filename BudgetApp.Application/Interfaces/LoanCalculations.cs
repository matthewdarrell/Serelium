namespace BudgetApp.Application.Interfaces;

/// <summary>
/// One row of an amortization schedule. Money is already rounded to cents.
/// </summary>
public sealed class LoanPayment
{
    public int PaymentNumber { get; set; }
    public DateTime PaymentDate { get; set; }
    public decimal PaymentAmount { get; set; }
    public decimal InterestPortion { get; set; }
    public decimal PrincipalPortion { get; set; }
    public decimal RemainingBalance { get; set; }

    /// <summary>
    /// Signed amount added to the simulated remaining balance on the last past row
    /// so that row shows the actual principal. Null when no adjustment was needed.
    /// </summary>
    public decimal? BalanceAdjustment { get; set; }

    /// <summary>True on rows rebuilt from the original terms for dates on or before as-of.</summary>
    public bool IsPast { get; set; }

    /// <summary>True on the first remaining payment.</summary>
    public bool IsNext { get; set; }
}

/// <summary>
/// Result of <see cref="Services.LoanAmortizationCalculator.Calculate"/>.
/// Totals and <see cref="PayoffDate"/> are null when the loan does not pay off
/// (payment does not cover interest, or the safety cap is hit).
/// A caller-supplied max payment count that stops early also leaves totals null,
/// and does not by itself set <see cref="NeverPaysOff"/>.
/// </summary>
public sealed class LoanAmortizationResult
{
    public IReadOnlyList<LoanPayment> Payments { get; init; } = [];
    public bool NeverPaysOff { get; init; }
    public bool HitSafetyCap { get; init; }

    /// <summary>Lump sum was at least the balance, or the balance was already zero. No payments were scheduled.</summary>
    public bool PaidOffImmediately { get; init; }

    public DateTime? PayoffDate { get; init; }
    public DateTime? NextPaymentDate { get; init; }
    public int? PaymentCount { get; init; }
    public decimal? TotalInterest { get; init; }
    public decimal? TotalPaid { get; init; }
    public decimal BalanceAfterLumpSum { get; init; }

    public bool PaysOff =>
        PaidOffImmediately
        || (PaymentCount is > 0 && Payments.Count > 0 && Payments[^1].RemainingBalance == 0m);
}

public sealed class LoanScenarioTotals
{
    public DateTime? PayoffDate { get; init; }
    public int? Payments { get; init; }
    public decimal? TotalInterest { get; init; }
    public bool PaysOff { get; init; }
}

/// <summary>
/// Baseline schedule versus an extra-payment scenario.
/// Interest saved and payments saved are null unless both sides pay off,
/// including when the baseline never pays off and the scenario does.
/// </summary>
public sealed class LoanWhatIfResult
{
    public LoanScenarioTotals Baseline { get; init; } = new();
    public LoanScenarioTotals Scenario { get; init; } = new();
    public decimal? InterestSaved { get; init; }
    public int? PaymentsSaved { get; init; }
}

public sealed class LoanInterestEstimate
{
    public decimal? Amount { get; init; }
    public string Note { get; init; } = "";
}

public static class LoanInterestMethods
{
    public const string Monthly = "Monthly";
    public const string DailySimple = "DailySimple";

    /// <summary>Daily simple interest on a fixed 365-day year, including in leap years.</summary>
    public const string DailySimple365 = "DailySimple365";

    /// <summary>
    /// Actual/actual daily simple interest (the same day count as <see cref="DailySimple"/>) on a schedule whose
    /// payment dates move to the next US business day when the scheduled day is a weekend or a Federal Reserve
    /// bank holiday. Interest accrues to the shifted date. Built for SoFi-style ACH AutoPay loans.
    /// </summary>
    public const string DailySimpleBusinessDay = "DailySimpleBusinessDay";

    public const string AllowedMessage =
        "Interest method must be Monthly, DailySimple, DailySimple365, or DailySimpleBusinessDay.";

    /// <summary>True only for <see cref="DailySimple"/> (actual/actual).</summary>
    public static bool IsDailySimple(string? method) =>
        string.Equals(method?.Trim(), DailySimple, StringComparison.OrdinalIgnoreCase);

    /// <summary>True only for <see cref="DailySimple365"/> (days / 365).</summary>
    public static bool IsDailySimple365(string? method) =>
        string.Equals(method?.Trim(), DailySimple365, StringComparison.OrdinalIgnoreCase);

    /// <summary>True only for <see cref="DailySimpleBusinessDay"/> (actual/actual, payments on US business days).</summary>
    public static bool IsDailySimpleBusinessDay(string? method) =>
        string.Equals(method?.Trim(), DailySimpleBusinessDay, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for any method that accrues interest day by day.</summary>
    public static bool IsDaily(string? method) =>
        IsDailySimple(method) || IsDailySimple365(method) || IsDailySimpleBusinessDay(method);

    /// <summary>True when scheduled payment dates move to the next US business day.</summary>
    public static bool ShiftsToBusinessDay(string? method) => IsDailySimpleBusinessDay(method);

    public static bool IsAllowed(string? method)
    {
        if (string.IsNullOrWhiteSpace(method))
            return true;
        var trimmed = method.Trim();
        return string.Equals(trimmed, Monthly, StringComparison.OrdinalIgnoreCase)
            || IsDaily(trimmed);
    }

    /// <summary>Null or whitespace becomes null. Known names become the canonical spelling. Unknown text is returned trimmed.</summary>
    public static string? Canonical(string? method)
    {
        if (string.IsNullOrWhiteSpace(method))
            return null;
        var trimmed = method.Trim();
        if (string.Equals(trimmed, Monthly, StringComparison.OrdinalIgnoreCase))
            return Monthly;
        if (IsDailySimple(trimmed))
            return DailySimple;
        if (IsDailySimple365(trimmed))
            return DailySimple365;
        if (IsDailySimpleBusinessDay(trimmed))
            return DailySimpleBusinessDay;
        return trimmed;
    }
}

public sealed class LoanNextPayment
{
    public DateTime Date { get; init; }
    public decimal Amount { get; init; }
    public decimal Interest { get; init; }
    public decimal Principal { get; init; }
}

/// <summary>Last scheduled payment on the remaining term, including a maturity balloon.</summary>
public sealed class LoanFinalPayment
{
    public DateTime Date { get; init; }
    public decimal Amount { get; init; }
}

public sealed class LoanAccrual
{
    public decimal Principal { get; init; }
    public decimal AccruedInterest { get; init; }
    public bool AccruedInterestEstimated { get; init; }
    public DateTime? BalanceAsOfDate { get; init; }
    public decimal PayoffBalance { get; init; }
    public string? InterestMethod { get; init; }
}

public sealed class LoanHistorySchedule
{
    public IReadOnlyList<LoanPayment> PastPayments { get; init; } = [];
    public LoanAmortizationResult Remaining { get; init; } = new();
    public decimal? OriginalScheduleExpectedPrincipal { get; init; }
    public decimal? ActualPrincipal { get; init; }
    public decimal? Difference { get; init; }

    /// <summary>
    /// Signed amount (actual − simulated) applied to the last past row when the
    /// simulated balance differs from the actual principal by more than one cent. Null when they match.
    /// </summary>
    public decimal? AdjustmentApplied { get; init; }

    public string Note { get; init; } = "";
    public decimal? LifetimeInterestPaidEstimate { get; init; }
    public string LifetimeInterestPaidNote { get; init; } = "";

    /// <summary>
    /// Interest already paid plus interest still due.
    /// Null when the loan does not pay off, or when past interest cannot be reconstructed.
    /// </summary>
    public decimal? TotalLifetimeInterest { get; init; }

    /// <summary>Says whether <see cref="TotalLifetimeInterest"/> is exact, includes an estimated past portion, or is unavailable.</summary>
    public string TotalLifetimeInterestNote { get; init; } = "";
}

public static class LoanWarningCodes
{
    public const string PaymentDoesNotCoverInterest = "PaymentDoesNotCoverInterest";
    public const string BalanceDrift = "BalanceDrift";
    public const string MissingPaymentAccount = "MissingPaymentAccount";
    public const string SafetyCapReached = "SafetyCapReached";
    public const string InterestRateMissing = "InterestRateMissing";
}

public sealed class LoanWarning
{
    public string Code { get; init; } = "";
    public string Message { get; init; } = "";
}

public sealed class LoanDriftCheck
{
    public bool CanEvaluate { get; init; }
    public bool IsDrift { get; init; }
    public decimal? ExpectedBalance { get; init; }
    public decimal? Threshold { get; init; }
}

public sealed class LoanSummary
{
    public int LoanId { get; init; }
    public string Name { get; init; } = "";
    public bool IsActive { get; init; }
    public decimal LoanBalance { get; init; }
    public decimal Principal { get; init; }
    public decimal AccruedInterest { get; init; }
    public bool AccruedInterestEstimated { get; init; }
    public DateTime? BalanceAsOfDate { get; init; }
    public decimal PayoffBalance { get; init; }
    public string? InterestMethod { get; init; }
    public LoanNextPayment? NextPayment { get; init; }
    public LoanFinalPayment? FinalPayment { get; init; }

    /// <summary>Effective first payment: the stored date, or the date derived from the start date.</summary>
    public DateTime? FirstPaymentDate { get; init; }

    /// <summary>True when <see cref="FirstPaymentDate"/> was stored on the loan. False when it was derived.</summary>
    public bool FirstPaymentDateStored { get; init; }

    public DateTime? MaturityDate { get; init; }
    public decimal InterestRate { get; init; }
    public decimal MonthlyPayment { get; init; }
    public int PaymentDay { get; init; }
    public int? PaymentAccountId { get; init; }
    public string? PaymentAccountName { get; init; }
    public DateTime? NextPaymentDate { get; init; }
    public DateTime? PayoffDate { get; init; }
    public int? PaymentsLeft { get; init; }
    public decimal? TotalInterestLeft { get; init; }

    /// <summary>
    /// Interest already paid plus <see cref="TotalInterestLeft"/>.
    /// Null when the loan does not pay off, or when past interest cannot be reconstructed.
    /// </summary>
    public decimal? TotalLifetimeInterest { get; init; }

    /// <summary>Says whether <see cref="TotalLifetimeInterest"/> is exact, includes an estimated past portion, or is unavailable.</summary>
    public string TotalLifetimeInterestNote { get; init; } = "";

    public decimal? TotalLeftToPay { get; init; }
    public decimal? OriginalAmount { get; init; }
    public DateTime? StartDate { get; init; }
    public decimal? PrincipalPaid { get; init; }
    public decimal? PercentPaidOff { get; init; }
    public decimal? InterestPaidThisYearEstimate { get; init; }
    public string InterestPaidThisYearNote { get; init; } = "";
    public bool NeverPaysOff { get; init; }
    public bool HitSafetyCap { get; init; }
    public IReadOnlyList<LoanWarning> Warnings { get; init; } = [];
    public DateTime AsOf { get; init; }
}
