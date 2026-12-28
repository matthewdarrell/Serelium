using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IAccountRepository : IRepository<Account>
{
    Task<IEnumerable<Account>> GetActiveAccountsAsync();
    Task<Account?> GetAccountWithTransactionsAsync(int accountId);
    /// <summary>
    /// Net worth of active accounts: cash minus credit-card <c>CurrentBalance</c> minus loan <c>LoanBalance</c>.
    /// </summary>
    Task<decimal> GetTotalBalanceAsync();
    Task<IEnumerable<T>> GetAccountsByTypeAsync<T>() where T : Account;
}
