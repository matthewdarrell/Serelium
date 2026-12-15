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
    public decimal InterestRate { get; init; }
    public decimal MonthlyPayment { get; init; }
    public int PaymentDay { get; init; }
    public int? PaymentAccountId { get; init; }
    public string? PaymentAccountName { get; init; }
    public DateTime? NextPaymentDate { get; init; }
    public DateTime? PayoffDate { get; init; }
    public int? PaymentsLeft { get; init; }
    public decimal? TotalInterestLeft { get; init; }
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
