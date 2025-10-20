using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IExpenseRepository : IRepository<Expense>
{
    Task<IEnumerable<Expense>> GetActiveExpensesAsync();
    Task<IEnumerable<Expense>> GetUpcomingExpensesAsync(int daysAhead = 30);
    Task<IEnumerable<Expense>> GetExpensesByCategoryAsync(string category);
    Task<IEnumerable<Expense>> GetRecurringExpensesAsync();
    Task<decimal> GetTotalMonthlyExpensesAsync();
    Task<Expense?> GetExpenseWithTransactionsAsync(int expenseId);
}
