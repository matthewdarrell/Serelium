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
    Task DeleteAccountAsync(int id);
    Task<decimal> GetTotalBalanceAsync();
    Task<bool> TransferFundsAsync(int fromAccountId, int toAccountId, decimal amount, string description);
}
