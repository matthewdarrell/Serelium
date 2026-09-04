using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IPantryItemRepository : IRepository<PantryItem>
{
    Task<IEnumerable<PantryItem>> GetActivePantryItemsAsync();
    Task<IEnumerable<PantryItem>> GetItemsWithStandingConsumptionAsync();
    Task<PantryItem?> GetPantryItemByNameAsync(string name);
    Task<bool> PantryItemNameExistsAsync(string name, int? excludeId = null);

    /// <summary>Count of recipe ingredient lines referencing this item (blocks deletion).</summary>
    Task<int> GetUsageCountAsync(int pantryItemId);
}
