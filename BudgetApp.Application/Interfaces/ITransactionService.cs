using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface ITransactionService
{
    Task<IEnumerable<Transaction>> GetTransactionsByAccountAsync(int accountId);
    Task<IEnumerable<Transaction>> GetAllTransactionsAsync();
    Task<Transaction?> GetTransactionByIdAsync(int id);
    Task<IEnumerable<Transaction>> GetTransactionsByExpenseIdAsync(int expenseId);
    Task<IEnumerable<Transaction>> GetTransactionsByIncomeIdAsync(int incomeId);
    Task<IEnumerable<Transaction>> GetTransactionsByTransferIdAsync(int transferId);
    Task<Transaction> CreateTransactionAsync(Transaction transaction);
    Task<Transaction> UpdateTransactionAsync(Transaction transaction);
    Task DeleteTransactionAsync(int id);
    Task DeleteTransactionsByIdsAsync(List<int> ids);
}
