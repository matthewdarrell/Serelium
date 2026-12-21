namespace BudgetApp.Core.Entities;

public class CheckingAccount : Account, IInterestBearingDeposit
{
    /// <inheritdoc />
    public decimal? Apy { get; set; }

    /// <inheritdoc />
    public int? InterestPostingDay { get; set; }
}
