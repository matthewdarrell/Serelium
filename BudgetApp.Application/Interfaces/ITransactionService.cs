using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface ITransactionService
{
    Task<IEnumerable<Transaction>> GetTransactionsByAccountAsync(int accountId);
    Task<IEnumerable<Transaction>> GetAllTransactionsAsync();
    Task<Transaction?> GetTransactionByIdAsync(int id);
    Task<Transaction> CreateTransactionAsync(Transaction transaction);
    Task<Transaction> UpdateTransactionAsync(Transaction transaction);
    Task DeleteTransactionAsync(int id);
    Task DeleteTransactionsByIdsAsync(List<int> ids);
    Task<int> GenerateProjectedTransactionsAsync(int daysAhead = 365);
    Task<IEnumerable<Transaction>> GetProjectedTransactionsForAccountAsync(int accountId);
    Task ClearProjectedTransactionsAsync();
}
