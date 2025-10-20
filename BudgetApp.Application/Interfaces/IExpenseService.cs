using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IExpenseService
{
    Task<IEnumerable<Expense>> GetAllExpensesAsync();
    Task<IEnumerable<Expense>> GetActiveExpensesAsync();
    Task<Expense?> GetExpenseByIdAsync(int id);
    Task<Expense?> GetExpenseWithTransactionsAsync(int id);
    Task<Expense> CreateExpenseAsync(Expense expense);
    Task<Expense> UpdateExpenseAsync(Expense expense);
    Task DeleteExpenseAsync(int id);
    Task<IEnumerable<Expense>> GetUpcomingExpensesAsync(int daysAhead = 30);
    Task<IEnumerable<Expense>> GetExpensesByCategoryAsync(string category);
    Task<IEnumerable<Expense>> GetRecurringExpensesAsync();
    Task<decimal> GetTotalMonthlyExpensesAsync();
    Task<bool> PayExpenseAsync(int expenseId, int accountId);
    Task<List<Expense>> BulkImportExpensesAsync(string tabSeparatedData);
    Task<int> DeleteAllExpensesAsync();
}
