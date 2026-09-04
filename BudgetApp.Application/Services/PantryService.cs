using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class PantryService : IPantryService
{
    private readonly IUnitOfWork _unitOfWork;

    public PantryService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<PantryItem>> GetAllPantryItemsAsync()
    {
        return await _unitOfWork.PantryItems.GetAllAsync();
    }

    public async Task<IEnumerable<PantryItem>> GetActivePantryItemsAsync()
    {
        return await _unitOfWork.PantryItems.GetActivePantryItemsAsync();
    }

    public async Task<PantryItem?> GetPantryItemByIdAsync(int id)
    {
        return await _unitOfWork.PantryItems.GetByIdAsync(id);
    }

    public async Task<PantryItem> CreatePantryItemAsync(PantryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        await ValidateAsync(item, excludeId: null);

        var newItem = new PantryItem
        {
            Name = item.Name.Trim(),
            Unit = item.Unit.Trim(),
            StoreSection = item.StoreSection?.Trim() ?? string.Empty,
            QuantityOnHand = item.QuantityOnHand,
            // A brand new item's quantity is accurate as of now, so the decay clock starts here
            // rather than leaving the first projection to fall back on CreatedDate.
            LastCountedDate = item.LastCountedDate ?? DateTime.UtcNow,
            PurchasePackSize = item.PurchasePackSize,
            EstimatedPrice = item.EstimatedPrice,
            SoldByWholePackOnly = item.SoldByWholePackOnly,
            IsStaple = item.IsStaple,
            ConsumptionQuantity = item.ConsumptionQuantity,
            ConsumptionFrequency = NormalizeFrequency(item),
            ConsumptionInterval = NormalizeInterval(item),
            Notes = item.Notes?.Trim() ?? string.Empty,
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        };

        var created = await _unitOfWork.PantryItems.AddAsync(newItem);
        await _unitOfWork.SaveChangesAsync();

        return created;
    }

    public async Task<PantryItem> UpdatePantryItemAsync(PantryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        await ValidateAsync(item, excludeId: item.Id);

        var existing = await _unitOfWork.PantryItems.GetByIdAsync(item.Id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Pantry item with ID {item.Id} not found.");
        }

        existing.Name = item.Name.Trim();
        existing.Unit = item.Unit.Trim();
        existing.StoreSection = item.StoreSection?.Trim() ?? string.Empty;
        existing.QuantityOnHand = item.QuantityOnHand;
        existing.LastCountedDate = item.LastCountedDate;
        existing.PurchasePackSize = item.PurchasePackSize;
        existing.EstimatedPrice = item.EstimatedPrice;
        existing.SoldByWholePackOnly = item.SoldByWholePackOnly;
        existing.IsStaple = item.IsStaple;
        existing.ConsumptionQuantity = item.ConsumptionQuantity;
        existing.ConsumptionFrequency = NormalizeFrequency(item);
        existing.ConsumptionInterval = NormalizeInterval(item);
        existing.Notes = item.Notes?.Trim() ?? string.Empty;
        existing.IsActive = item.IsActive;
        existing.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.PantryItems.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
    }

    public async Task DeletePantryItemAsync(int id)
    {
        var canDelete = await CanDeletePantryItemAsync(id);
        if (!canDelete)
        {
            var usageCount = await GetUsageCountAsync(id);
            throw new InvalidOperationException(
                $"Cannot delete pantry item. It is currently used by {usageCount} recipe ingredient(s).");
        }

        await _unitOfWork.PantryItems.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<bool> CanDeletePantryItemAsync(int id)
    {
        return await GetUsageCountAsync(id) == 0;
    }

    public async Task<int> GetUsageCountAsync(int id)
    {
        return await _unitOfWork.PantryItems.GetUsageCountAsync(id);
    }

    public async Task<PantryItem> RecountAsync(int id, decimal quantityOnHand, DateTime? countedOn = null)
    {
        if (quantityOnHand < 0)
        {
            throw new InvalidOperationException("Counted quantity cannot be negative.");
        }

        var existing = await _unitOfWork.PantryItems.GetByIdAsync(id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Pantry item with ID {id} not found.");
        }

        existing.QuantityOnHand = quantityOnHand;
        existing.LastCountedDate = countedOn ?? DateTime.UtcNow;
        existing.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.PantryItems.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
    }

    public async Task<PantryItem> AddStockAsync(int id, decimal quantityToAdd, DateTime? purchasedOn = null)
    {
        if (quantityToAdd < 0)
        {
            throw new InvalidOperationException("Quantity to add cannot be negative.");
        }

        var existing = await _unitOfWork.PantryItems.GetByIdAsync(id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Pantry item with ID {id} not found.");
        }

        var asOf = purchasedOn ?? DateTime.UtcNow;

        // Restocking on top of a stale count would re-inflate a quantity that has since been
        // consumed, so decay the old snapshot to the purchase date before adding to it.
        var projectedBeforePurchase = Core.Common.PantryDepletionCalculator
            .ProjectQuantityAt(existing, asOf);

        existing.QuantityOnHand = Math.Max(0m, projectedBeforePurchase) + quantityToAdd;
        existing.LastCountedDate = asOf;
        existing.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.PantryItems.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
    }

    // ---- Validation ----

    private async Task ValidateAsync(PantryItem item, int? excludeId)
    {
        if (string.IsNullOrWhiteSpace(item.Name))
        {
            throw new InvalidOperationException("Pantry item name is required.");
        }

        if (string.IsNullOrWhiteSpace(item.Unit))
        {
            throw new InvalidOperationException("Pantry item unit is required.");
        }

        // PurchasePackSize is a divisor for UnitPrice; zero would make every price meaningless.
        if (item.PurchasePackSize <= 0)
        {
            throw new InvalidOperationException("Purchase pack size must be greater than zero.");
        }

        if (item.EstimatedPrice < 0)
        {
            throw new InvalidOperationException("Estimated price cannot be negative.");
        }

        if (item.ConsumptionQuantity is < 0)
        {
            throw new InvalidOperationException("Consumption quantity cannot be negative.");
        }

        if (item.ConsumptionInterval is <= 0)
        {
            throw new InvalidOperationException("Consumption interval must be greater than zero.");
        }

        // "Assume always on hand" and "consumed at a known rate" are contradictory claims. Silently
        // letting IsStaple win would hide the consumption rate the user just entered.
        if (item.IsStaple && item.ConsumptionQuantity is > 0)
        {
            throw new InvalidOperationException(
                "A staple item cannot also have a standing consumption rate. Staples are assumed always on hand.");
        }

        var nameExists = await _unitOfWork.PantryItems.PantryItemNameExistsAsync(item.Name.Trim(), excludeId);
        if (nameExists)
        {
            throw new InvalidOperationException($"A pantry item named '{item.Name.Trim()}' already exists.");
        }
    }

    /// <summary>Drops a frequency with no quantity behind it, so "no standing consumption" is one state.</summary>
    private static string? NormalizeFrequency(PantryItem item)
    {
        if (item.ConsumptionQuantity is not > 0)
            return null;

        return string.IsNullOrWhiteSpace(item.ConsumptionFrequency)
            ? "Weekly"
            : item.ConsumptionFrequency.Trim();
    }

    private static int? NormalizeInterval(PantryItem item)
    {
        if (item.ConsumptionQuantity is not > 0)
            return null;

        return item.ConsumptionInterval is > 1 ? item.ConsumptionInterval : null;
    }
}
