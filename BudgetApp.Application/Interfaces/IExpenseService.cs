using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IExpenseService
{
    Task<IEnumerable<Expense>> GetAllExpensesAsync();
    Task<IEnumerable<Expense>> GetActiveExpensesAsync();
    Task<Expense?> GetExpenseByIdAsync(int id);
    Task<Expense?> GetExpenseWithTransactionsAsync(int id);
    Task<Expense> CreateExpenseAsync(Expense expense);

    /// <summary>
    /// Writes <paramref name="expense"/> onto the stored row. Overlay fields go to an
    /// <c>ExpenseOverride</c> when a plan is active and the row is real.
    /// Callers must set <see cref="Expense.AmountPolicy"/> and <see cref="Expense.MatchAlias"/>
    /// to the values that should remain. A new <see cref="Expense"/> defaults those to
    /// <c>Unset</c> and null, and this method copies that onto the real row.
    /// </summary>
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
