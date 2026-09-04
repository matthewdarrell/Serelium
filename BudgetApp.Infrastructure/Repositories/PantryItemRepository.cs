using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class PantryItemRepository : Repository<PantryItem>, IPantryItemRepository
{
    public PantryItemRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<PantryItem>> GetActivePantryItemsAsync()
    {
        return await _dbSet
            .Where(p => p.IsActive)
            .OrderBy(p => p.StoreSection)
            .ThenBy(p => p.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<PantryItem>> GetItemsWithStandingConsumptionAsync()
    {
        return await _dbSet
            .Where(p => p.IsActive && !p.IsStaple && p.ConsumptionQuantity != null && p.ConsumptionQuantity > 0)
            .OrderBy(p => p.Name)
            .ToListAsync();
    }

    public async Task<PantryItem?> GetPantryItemByNameAsync(string name)
    {
        return await _dbSet.FirstOrDefaultAsync(p => p.Name == name);
    }

    public async Task<bool> PantryItemNameExistsAsync(string name, int? excludeId = null)
    {
        // Case-insensitive: "Protein Powder" and "protein powder" are the same pantry item, and
        // letting both exist would split its on-hand count across two rows.
        var normalized = (name ?? string.Empty).Trim().ToLower();
        var query = _dbSet.AsNoTracking().Where(p => p.Name.ToLower() == normalized);

        if (excludeId.HasValue)
        {
            query = query.Where(p => p.Id != excludeId.Value);
        }

        return await query.AnyAsync();
    }

    public async Task<int> GetUsageCountAsync(int pantryItemId)
    {
        return await _context.Set<RecipeIngredient>()
            .CountAsync(ri => ri.PantryItemId == pantryItemId);
    }
}
