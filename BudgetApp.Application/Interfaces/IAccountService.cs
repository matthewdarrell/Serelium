using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IAccountService
{
    Task<IEnumerable<Account>> GetAllAccountsAsync();
    Task<IEnumerable<Account>> GetActiveAccountsAsync();
    Task<Account?> GetAccountByIdAsync(int id);
    Task<Account?> GetAccountWithTransactionsAsync(int id);
    Task<Account> CreateAccountAsync(Account account);
    Task<Account> UpdateAccountAsync(Account account);

    /// <summary>Sets <see cref="Account.Balance"/> on a checking or savings account.</summary>
    Task<Account?> UpdateCashBalanceAsync(int accountId, decimal balance);

    /// <summary>
    /// Sets credit-card debt (<see cref="CreditCardAccount.CurrentBalance"/>) and/or statement balance.
    /// <see cref="Account.Balance"/> is rewritten to available credit.
    /// </summary>
    Task<Account?> UpdateCreditCardBalancesAsync(int accountId, decimal? currentBalance, decimal? statementBalance);

    /// <summary>
    /// Sets <see cref="LoanAccount.LoanBalance"/> and rewrites <see cref="Account.Balance"/> to the negated principal.
    /// Clears accrued interest and its as-of date, because that split is no longer known.
    /// </summary>
    Task<Account?> UpdateLoanPrincipalAsync(int accountId, decimal loanBalance);

    /// <summary>
    /// Derives principal and accrued interest from a payoff balance using daily simple interest
    /// since the last payment day. APR 0 stores the payoff as principal and zero accrued interest.
    /// </summary>
    Task<Account?> UpdateLoanFromPayoffAsync(int accountId, decimal payoffBalance, DateTime asOf);

    Task DeleteAccountAsync(int id);

    /// <summary>
    /// Net worth of active accounts in the current plan: cash minus card debt minus loan debt.
    /// </summary>
    Task<decimal> GetTotalBalanceAsync();

    /// <summary>
    /// Cash, card debt, loan debt, and net worth from overlay-aware active accounts.
    /// </summary>
    Task<PortfolioTotals> GetPortfolioTotalsAsync();

    Task<bool> TransferFundsAsync(int fromAccountId, int toAccountId, decimal amount, string description);
}
