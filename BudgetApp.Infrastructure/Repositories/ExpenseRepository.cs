using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class ExpenseRepository : Repository<Expense>, IExpenseRepository
{
    public ExpenseRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Expense>> GetActiveExpensesAsync()
    {
        var expenses = await _dbSet
            .Where(e => e.IsActive)
            .ToListAsync();

        // Sort by calculated NextDueDate in memory
        return expenses.OrderBy(e => e.NextDueDate);
    }

    public async Task<IEnumerable<Expense>> GetUpcomingExpensesAsync(int daysAhead = 30)
    {
        var targetDate = DateTime.Today.AddDays(daysAhead);

        var expenses = await _dbSet
            .Where(e => e.IsActive)
            .ToListAsync();

        // Filter and sort by calculated NextDueDate in memory
        return expenses
            .Where(e => e.NextDueDate <= targetDate)
            .OrderBy(e => e.NextDueDate);
    }

    public async Task<IEnumerable<Expense>> GetExpensesByCategoryAsync(string category)
    {
        return await _dbSet
            .Where(e => e.IsActive && e.Category == category)
            .OrderBy(e => e.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Expense>> GetRecurringExpensesAsync()
    {
        var expenses = await _dbSet
            .Where(e => e.IsActive && !string.IsNullOrEmpty(e.Frequency))
            .ToListAsync();

        // Sort by calculated NextDueDate in memory
        return expenses.OrderBy(e => e.NextDueDate);
    }

    public async Task<decimal> GetTotalMonthlyExpensesAsync()
    {
        return await _dbSet
            .Where(e => e.IsActive && e.Frequency.ToLower() == "monthly")
            .SumAsync(e => e.Amount);
    }

    public async Task<Expense?> GetExpenseWithTransactionsAsync(int expenseId)
    {
        return await _dbSet
            .Include(e => e.Transactions)
            .FirstOrDefaultAsync(e => e.Id == expenseId);
    }
}
