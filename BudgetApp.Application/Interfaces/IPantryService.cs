using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IPantryService
{
    Task<IEnumerable<PantryItem>> GetAllPantryItemsAsync();
    Task<IEnumerable<PantryItem>> GetActivePantryItemsAsync();
    Task<PantryItem?> GetPantryItemByIdAsync(int id);
    Task<PantryItem> CreatePantryItemAsync(PantryItem item);
    Task<PantryItem> UpdatePantryItemAsync(PantryItem item);
    Task DeletePantryItemAsync(int id);

    /// <summary>Whether the item can be hard-deleted (no recipe references it).</summary>
    Task<bool> CanDeletePantryItemAsync(int id);

    /// <summary>Count of recipe ingredient lines referencing this item.</summary>
    Task<int> GetUsageCountAsync(int id);

    /// <summary>
    /// Records a physical count: sets QuantityOnHand and stamps LastCountedDate together.
    /// This pairing is what keeps the decay model honest — a quantity without a fresh date would
    /// be silently re-decayed from the old count date and read far too low.
    /// </summary>
    Task<PantryItem> RecountAsync(int id, decimal quantityOnHand, DateTime? countedOn = null);

    /// <summary>
    /// Adds to the on-hand quantity after a shopping trip and re-stamps the count date.
    /// Used by the grocery list's "mark purchased" flow in Phase 2.
    /// </summary>
    Task<PantryItem> AddStockAsync(int id, decimal quantityToAdd, DateTime? purchasedOn = null);
}
