using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

/// <summary>
/// On-demand pantry depletion projection. Nothing is persisted or pre-generated — quantities are
/// decayed forward from each item's counted snapshot every time this is called, exactly like
/// IProjectionService derives balances from recurring items.
/// </summary>
public interface IPantryProjectionService
{
    /// <summary>
    /// Depletion outlook for every active, non-staple item, ordered soonest-run-out first so the
    /// things you need to buy surface at the top.
    /// </summary>
    Task<IEnumerable<PantryDepletionSummary>> GetDepletionProjectionAsync(int daysAhead = 90);

    /// <summary>Depletion outlook for a single item, or null if it doesn't exist.</summary>
    Task<PantryDepletionSummary?> GetItemDepletionAsync(int pantryItemId, int daysAhead = 90);

    /// <summary>
    /// Items projected to run out within <paramref name="withinDays"/> — the "buy these" shortlist
    /// backing the pantry page's warning count and, in Phase 2, the grocery list's restock section.
    /// </summary>
    Task<IEnumerable<PantryDepletionSummary>> GetItemsRunningOutAsync(int withinDays = 14);
}
