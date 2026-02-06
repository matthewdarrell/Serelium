using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class BudgetPlanRepository : Repository<BudgetPlan>, IBudgetPlanRepository
{
    public BudgetPlanRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<BudgetPlan>> GetActivePlansAsync()
    {
        return await _dbSet
            .Where(p => p.IsActive)
            .OrderBy(p => p.Name)
            .ToListAsync();
    }

    public async Task<BudgetPlan?> GetPlanByNameAsync(string name)
    {
        return await _dbSet
            .FirstOrDefaultAsync(p => p.Name == name);
    }

    public async Task<bool> PlanNameExistsAsync(string name, int? excludeId = null)
    {
        if (excludeId.HasValue)
        {
            return await _dbSet.AnyAsync(p => p.Name == name && p.Id != excludeId.Value);
        }
        return await _dbSet.AnyAsync(p => p.Name == name);
    }
}
