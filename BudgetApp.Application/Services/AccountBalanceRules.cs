using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Services;

/// <summary>
/// Keeps <see cref="Account.Balance"/> aligned with the Accounts and Loans pages.
/// Credit cards store debt on <see cref="CreditCardAccount.CurrentBalance"/>.
/// <see cref="Account.Balance"/> is available credit (limit − debt), or 0 when the card has no limit.
/// Loans store principal on <see cref="LoanAccount.LoanBalance"/> and keep Balance as that amount negated.
/// </summary>
public static class AccountBalanceRules
{
    public static void ApplyCreditCardBalanceSemantics(CreditCardAccount card)
    {
        card.Balance = card.AvailableCredit ?? 0m;
    }

    public static void ApplyLoanBalanceSemantics(LoanAccount loan)
    {
        loan.Balance = -loan.LoanBalance;
    }
}
