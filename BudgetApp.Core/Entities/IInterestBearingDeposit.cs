namespace BudgetApp.Core.Entities;

/// <summary>
/// Checking and savings accounts that can earn interest. Null or 0 APY earns nothing,
/// so an account that never set these fields projects exactly as before.
/// See <see cref="BudgetApp.Core.Common.InterestAccrualCalculator"/> for the math.
/// </summary>
public interface IInterestBearingDeposit
{
    /// <summary>Annual percentage yield as a percent (4.00 means 4.00%). Null or 0 = no interest.</summary>
    decimal? Apy { get; set; }

    /// <summary>Day of month interest posts (1-31, clamped to month-end). Null = last day of the month.</summary>
    int? InterestPostingDay { get; set; }
}
