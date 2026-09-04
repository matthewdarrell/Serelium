using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// Projects when pantry items run out. All math lives in PantryDepletionCalculator; this service
/// only loads data and shapes DTOs, so the depletion rules stay testable without a DbContext and
/// can be reused unchanged by the Phase 2 grocery list and Phase 3 budget forecast.
/// </summary>
public class PantryProjectionService : IPantryProjectionService
{
    private readonly IUnitOfWork _unitOfWork;

    public PantryProjectionService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<PantryDepletionSummary>> GetDepletionProjectionAsync(int daysAhead = 90)
    {
        var items = await _unitOfWork.PantryItems.GetAllNoTrackingAsync();
        var today = DateTime.UtcNow.Date;

        var summaries = items
            .Where(IsProjectable)
            .Select(item => BuildSummary(item, today, daysAhead))
            .ToList();

        // Soonest run-out first; items that never run out sort last but stay visible, since a
        // recipe-driven item with no standing rate is legitimate, not an error.
        return summaries
            .OrderBy(s => s.RunOutDate ?? DateTime.MaxValue)
            .ThenBy(s => s.Name)
            .ToList();
    }

    public async Task<PantryDepletionSummary?> GetItemDepletionAsync(int pantryItemId, int daysAhead = 90)
    {
        var item = await _unitOfWork.PantryItems.GetByIdNoTrackingAsync(pantryItemId);
        if (item == null)
            return null;

        return BuildSummary(item, DateTime.UtcNow.Date, daysAhead);
    }

    public async Task<IEnumerable<PantryDepletionSummary>> GetItemsRunningOutAsync(int withinDays = 14)
    {
        var all = await GetDepletionProjectionAsync(withinDays);
        return all.Where(s => s.RunOutDate.HasValue).ToList();
    }

    /// <summary>
    /// Staples are excluded because they are declared "assume always on hand" — projecting a
    /// run-out date for salt would be noise. Inactive items are excluded outright.
    /// </summary>
    private static bool IsProjectable(PantryItem item) => item.IsActive && !item.IsStaple;

    private static PantryDepletionSummary BuildSummary(PantryItem item, DateTime today, int daysAhead)
    {
        // Phase 1 has no meal plan, so standing consumption is the only demand source. Phase 2
        // passes the meal plan's dated pull on this item into the same two calls.
        var runOutDate = PantryDepletionCalculator.CalculateRunOutDate(item, today, daysAhead);

        return new PantryDepletionSummary
        {
            PantryItemId = item.Id,
            Name = item.Name,
            Unit = item.Unit,
            StoreSection = item.StoreSection,
            CountedQuantity = item.QuantityOnHand,
            ProjectedQuantityNow = PantryDepletionCalculator.ProjectQuantityAt(item, today),
            DailyConsumptionRate = item.DailyConsumptionRate,
            RunOutDate = runOutDate,
            DaysUntilRunOut = runOutDate.HasValue
                ? Math.Max(0, (int)(runOutDate.Value - today).TotalDays)
                : null,
            LastCountedDate = item.LastCountedDate,
            IsStale = PantryDepletionCalculator.IsCountStale(item, today)
        };
    }
}
