using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class IncomeRepository : Repository<Income>, IIncomeRepository
{
    public IncomeRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Income>> GetActiveIncomesAsync()
    {
        var incomes = await _dbSet
            .Where(i => i.IsActive)
            .ToListAsync();

        // Sort by calculated NextDueDate in memory
        return incomes.OrderBy(i => i.NextDueDate);
    }

    public async Task<IEnumerable<Income>> GetUpcomingIncomesAsync(int daysAhead = 30)
    {
        var targetDate = DateTime.Today.AddDays(daysAhead);

        var incomes = await _dbSet
            .Where(i => i.IsActive)
            .ToListAsync();

        // Filter and sort by calculated NextDueDate in memory
        return incomes
            .Where(i => i.NextDueDate <= targetDate)
            .OrderBy(i => i.NextDueDate);
    }

    public async Task<IEnumerable<Income>> GetIncomesByCategoryAsync(string category)
    {
        // Note: This method signature still uses string for backwards compatibility
        // but it's not functional with the new Category entity system
        // TODO: Update callers to use CategoryId filtering instead
        return await _dbSet
            .Where(i => i.IsActive)
            .OrderBy(i => i.Name)
            .ToListAsync();
    }

    public async Task<decimal> GetTotalMonthlyIncomesAsync()
    {
        return await _dbSet
            .Where(i => i.IsActive && i.Frequency.ToLower() == "monthly"
                && (i.FrequencyInterval == null || i.FrequencyInterval == 1))
            .SumAsync(i => i.Amount);
    }

    public async Task<Income?> GetIncomeWithTransactionsAsync(int incomeId)
    {
        return await _dbSet
            .Include(i => i.Transactions)
            .FirstOrDefaultAsync(i => i.Id == incomeId);
    }
}
