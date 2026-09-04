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

    public override async Task<IEnumerable<Expense>> GetAllAsync()
    {
        return await _dbSet
            .Include(e => e.Category)
            .ToListAsync();
    }

    public override async Task<Expense?> GetByIdAsync(int id)
    {
        return await _dbSet
            .Include(e => e.Category)
            .FirstOrDefaultAsync(e => e.Id == id);
    }

    public async Task<IEnumerable<Expense>> GetActiveExpensesAsync()
    {
        var expenses = await _dbSet
            .Include(e => e.Category)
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
        // Note: This method signature still uses string for backwards compatibility
        // but it's not functional with the new Category entity system
        // TODO: Update callers to use CategoryId filtering instead
        return await _dbSet
            .Where(e => e.IsActive)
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
            .Where(e => e.IsActive && e.Frequency.ToLower() == "monthly"
                && (e.FrequencyInterval == null || e.FrequencyInterval == 1))
            .SumAsync(e => e.Amount);
    }

    public async Task<Expense?> GetExpenseWithTransactionsAsync(int expenseId)
    {
        return await _dbSet
            .Include(e => e.Transactions)
            .FirstOrDefaultAsync(e => e.Id == expenseId);
    }
}
