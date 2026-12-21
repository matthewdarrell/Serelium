namespace BudgetApp.Core.Entities;

public class SavingsAccount : Account, IInterestBearingDeposit
{
    /// <inheritdoc />
    public decimal? Apy { get; set; }

    /// <inheritdoc />
    public int? InterestPostingDay { get; set; }
}
