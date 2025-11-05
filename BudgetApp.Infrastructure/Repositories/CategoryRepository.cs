using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class CategoryRepository : Repository<Category>, ICategoryRepository
{
    public CategoryRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Category>> GetActiveCategoriesAsync()
    {
        return await _dbSet
            .Where(c => c.IsActive)
            .OrderBy(c => c.Type)
            .ThenBy(c => c.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Category>> GetCategoriesByTypeAsync(CategoryType type)
    {
        return await _dbSet
            .Where(c => c.IsActive && c.Type == type)
            .OrderBy(c => c.Name)
            .ToListAsync();
    }

    public async Task<Category?> GetCategoryByNameAsync(string name)
    {
        return await _dbSet
            .FirstOrDefaultAsync(c => c.Name == name);
    }

    public async Task<bool> CategoryNameExistsAsync(string name, int? excludeId = null)
    {
        var query = _dbSet.AsNoTracking().Where(c => c.Name == name);

        if (excludeId.HasValue)
        {
            query = query.Where(c => c.Id != excludeId.Value);
        }

        return await query.AnyAsync();
    }

    public async Task<int> GetUsageCountAsync(int categoryId)
    {
        var expenseCount = await _context.Set<Expense>().CountAsync(e => e.CategoryId == categoryId);
        var incomeCount = await _context.Set<Income>().CountAsync(i => i.CategoryId == categoryId);
        var transferCount = await _context.Set<Transfer>().CountAsync(t => t.CategoryId == categoryId);
        var transactionCount = await _context.Set<Transaction>().CountAsync(t => t.CategoryId == categoryId);

        return expenseCount + incomeCount + transferCount + transactionCount;
    }
}
