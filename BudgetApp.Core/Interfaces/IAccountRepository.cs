using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IAccountRepository : IRepository<Account>
{
    Task<IEnumerable<Account>> GetActiveAccountsAsync();
    Task<Account?> GetAccountWithTransactionsAsync(int accountId);
    Task<decimal> GetTotalBalanceAsync();
    Task<IEnumerable<T>> GetAccountsByTypeAsync<T>() where T : Account;
}
