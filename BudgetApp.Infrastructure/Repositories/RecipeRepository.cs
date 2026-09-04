using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class RecipeRepository : Repository<Recipe>, IRecipeRepository
{
    public RecipeRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Recipe>> GetActiveRecipesAsync()
    {
        return await _dbSet
            .Where(r => r.IsActive)
            .OrderBy(r => r.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Recipe>> GetRecipesWithIngredientsAsync()
    {
        // Eagerly hydrated so cost calculation never lazy-loads per ingredient (N+1).
        return await _dbSet
            .Include(r => r.Ingredients)
                .ThenInclude(i => i.PantryItem)
            .OrderBy(r => r.Name)
            .ToListAsync();
    }

    public async Task<Recipe?> GetRecipeWithIngredientsAsync(int id)
    {
        return await _dbSet
            .Include(r => r.Ingredients)
                .ThenInclude(i => i.PantryItem)
            .FirstOrDefaultAsync(r => r.Id == id);
    }

    public async Task<bool> RecipeNameExistsAsync(string name, int? excludeId = null)
    {
        var normalized = (name ?? string.Empty).Trim().ToLower();
        var query = _dbSet.AsNoTracking().Where(r => r.Name.ToLower() == normalized);

        if (excludeId.HasValue)
        {
            query = query.Where(r => r.Id != excludeId.Value);
        }

        return await query.AnyAsync();
    }
}
