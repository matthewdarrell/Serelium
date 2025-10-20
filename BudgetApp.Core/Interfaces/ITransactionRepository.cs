using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface ITransactionRepository : IRepository<Transaction>
{
    Task<IEnumerable<Transaction>> GetTransactionsByAccountAsync(int accountId);
    Task<IEnumerable<Transaction>> GetTransactionsByDateRangeAsync(DateTime startDate, DateTime endDate);
    Task<IEnumerable<Transaction>> GetTransactionsByCategoryAsync(string category);
    Task<IEnumerable<Transaction>> GetTransactionsByTypeAsync(string transactionType);
    Task<decimal> GetTotalIncomeAsync(DateTime? startDate = null, DateTime? endDate = null);
    Task<decimal> GetTotalExpensesAsync(DateTime? startDate = null, DateTime? endDate = null);
    Task<IEnumerable<Transaction>> GetRecentTransactionsAsync(int count = 10);
    Task DeleteByIdsAsync(List<int> ids);
}
