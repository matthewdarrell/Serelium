using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Type-correct cash, card debt, loan debt, and net worth across a set of accounts.
/// Checking and savings contribute <see cref="Account.Balance"/>.
/// Credit cards contribute <see cref="CreditCardAccount.CurrentBalance"/> (debt), never the
/// stale or available-credit figure stored on <see cref="Account.Balance"/>.
/// Loans contribute <see cref="LoanAccount.LoanBalance"/> (principal), never the negated
/// <see cref="Account.Balance"/>.
/// Net worth is cash minus card debt minus loan debt.
/// </summary>
public static class PortfolioBalanceRules
{
    public static bool IsCashAccount(Account account) =>
        account is CheckingAccount or SavingsAccount
        || (account is not CreditCardAccount && account is not LoanAccount);

    /// <summary>
    /// The figure a person should read for this account: cash balance, card debt, or loan principal.
    /// </summary>
    public static decimal DisplayAmount(Account account) => account switch
    {
        CreditCardAccount card => card.CurrentBalance,
        LoanAccount loan => loan.LoanBalance,
        _ => account.Balance
    };

    public static PortfolioTotals FromAccounts(IEnumerable<Account> accounts)
    {
        decimal cash = 0m;
        decimal cardDebt = 0m;
        decimal loanDebt = 0m;
        decimal totalCreditLimit = 0m;
        decimal limitedCardDebt = 0m;
        decimal availableCredit = 0m;
        var cashAccountCount = 0;
        var cardCount = 0;
        var loanCount = 0;
        var cardsWithLimit = 0;

        foreach (var account in accounts)
        {
            if (!account.IsActive)
                continue;

            switch (account)
            {
                case CreditCardAccount card:
                    cardCount++;
                    cardDebt += card.CurrentBalance;
                    if (card.CreditLimit is decimal limit)
                    {
                        cardsWithLimit++;
                        totalCreditLimit += limit;
                        limitedCardDebt += card.CurrentBalance;
                        availableCredit += card.AvailableCredit ?? 0m;
                    }
                    break;

                case LoanAccount loan:
                    loanCount++;
                    loanDebt += loan.LoanBalance;
                    break;

                default:
                    cashAccountCount++;
                    cash += account.Balance;
                    break;
            }
        }

        decimal? utilization = totalCreditLimit > 0m
            ? Math.Round(limitedCardDebt / totalCreditLimit * 100m, 1, MidpointRounding.AwayFromZero)
            : null;

        return new PortfolioTotals
        {
            Cash = cash,
            CardDebt = cardDebt,
            LoanDebt = loanDebt,
            TotalCreditLimit = totalCreditLimit,
            AvailableCredit = availableCredit,
            UtilizationPercent = utilization,
            CashAccountCount = cashAccountCount,
            CardCount = cardCount,
            CardsWithLimitCount = cardsWithLimit,
            ActiveLoanCount = loanCount
        };
    }
}

/// <summary>Snapshot of cash, debt, and net worth for the KPI strip.</summary>
public sealed class PortfolioTotals
{
    public decimal Cash { get; init; }
    public decimal CardDebt { get; init; }
    public decimal LoanDebt { get; init; }
    public decimal NetWorth => Cash - CardDebt - LoanDebt;
    public decimal TotalCreditLimit { get; init; }
    public decimal AvailableCredit { get; init; }
    public decimal? UtilizationPercent { get; init; }
    public int CashAccountCount { get; init; }
    public int CardCount { get; init; }
    public int CardsWithLimitCount { get; init; }
    public int ActiveLoanCount { get; init; }
}
