using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for PantryProjectionService following user-centric testing philosophy.
///
/// This is the service behind "when do I run out of protein shakes?" — the pantry page's
/// equivalent of the accounts page's overdraft warning.
/// </summary>
public class PantryProjectionServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PantryService _pantryService;
    private readonly PantryProjectionService _projectionService;

    public PantryProjectionServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _pantryService = new PantryService(_unitOfWork);
        _projectionService = new PantryProjectionService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<PantryItem> CreateItemAsync(
        string name,
        decimal quantityOnHand,
        decimal? consumptionQuantity = null,
        string consumptionFrequency = "Weekly",
        bool isStaple = false,
        DateTime? countedOn = null)
    {
        var item = await _pantryService.CreatePantryItemAsync(new PantryItem
        {
            Name = name,
            Unit = "each",
            StoreSection = "Grocery",
            QuantityOnHand = quantityOnHand,
            PurchasePackSize = 1m,
            EstimatedPrice = 1m,
            ConsumptionQuantity = consumptionQuantity,
            ConsumptionFrequency = consumptionFrequency,
            IsStaple = isStaple
        });

        if (countedOn.HasValue)
        {
            item = await _pantryService.RecountAsync(item.Id, quantityOnHand, countedOn.Value);
        }

        return item;
    }

    #endregion

    [Fact]
    public async Task UserViewsPantryProjection_ForProteinShakes_ShouldSeeRunOutDate()
    {
        // Arrange - The real case: 30 shakes, 6 a week
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 6m);

        // Act
        var summaries = (await _projectionService.GetDepletionProjectionAsync(90)).ToList();

        // Assert - 30 / (6/7 per day) = 35 days
        var shakes = Assert.Single(summaries);
        Assert.Equal("Protein Shakes", shakes.Name);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(35), shakes.RunOutDate);
        Assert.Equal(35, shakes.DaysUntilRunOut);
    }

    [Fact]
    public async Task UserViewsPantryProjection_WithStaleCount_ShouldSeeDecayedQuantityNotStoredOne()
    {
        // Arrange - 30 counted 14 days ago at 1/day
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 7m,
            countedOn: DateTime.UtcNow.Date.AddDays(-14));

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(90)).Single();

        // Assert - The user must see 16, not the stored 30
        Assert.Equal(30m, summary.CountedQuantity);
        Assert.Equal(16m, summary.ProjectedQuantityNow);
    }

    [Fact]
    public async Task UserViewsPantryProjection_ShouldExcludeStaples()
    {
        // Arrange - Salt is declared "assume always on hand"
        await CreateItemAsync("Salt", 1m, isStaple: true);
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 6m);

        // Act
        var summaries = (await _projectionService.GetDepletionProjectionAsync(90)).ToList();

        // Assert - Projecting a run-out for salt would be noise
        Assert.Single(summaries);
        Assert.Equal("Protein Shakes", summaries[0].Name);
    }

    [Fact]
    public async Task UserViewsPantryProjection_ShouldExcludeInactiveItems()
    {
        // Arrange
        var retired = await CreateItemAsync("Old Snack", 10m, consumptionQuantity: 7m);
        retired.IsActive = false;
        await _pantryService.UpdatePantryItemAsync(retired);

        // Act
        var summaries = await _projectionService.GetDepletionProjectionAsync(90);

        // Assert
        Assert.Empty(summaries);
    }

    [Fact]
    public async Task UserViewsPantryProjection_ForItemNothingConsumes_ShouldSeeNoRunOutDate()
    {
        // Arrange - Canned goods with no standing rate
        await CreateItemAsync("Canned Beans", 12m, consumptionQuantity: null);

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(90)).Single();

        // Assert - It still appears (it's real stock), but claims no run-out date
        Assert.Null(summary.RunOutDate);
        Assert.Null(summary.DaysUntilRunOut);
        Assert.True(summary.HasNoConsumption);
    }

    [Fact]
    public async Task UserViewsPantryProjection_ShouldSeeSoonestRunOutFirst()
    {
        // Arrange - Three items running out at different times
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 7m);   // 30 days
        await CreateItemAsync("Pepsi Zero", 10m, consumptionQuantity: 14m);      // 5 days
        await CreateItemAsync("Liquid IV", 20m, consumptionQuantity: 7m);        // 20 days

        // Act
        var summaries = (await _projectionService.GetDepletionProjectionAsync(90)).ToList();

        // Assert - What you need to buy soonest surfaces at the top
        Assert.Equal(new[] { "Pepsi Zero", "Liquid IV", "Protein Shakes" }, summaries.Select(s => s.Name));
    }

    [Fact]
    public async Task UserViewsPantryProjection_ShouldSortNeverRunningOutItemsLast()
    {
        // Arrange
        await CreateItemAsync("Canned Beans", 12m, consumptionQuantity: null);
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 7m);

        // Act
        var summaries = (await _projectionService.GetDepletionProjectionAsync(90)).ToList();

        // Assert - Items with a deadline outrank items without one, but nothing is hidden
        Assert.Equal("Protein Shakes", summaries[0].Name);
        Assert.Equal("Canned Beans", summaries[1].Name);
    }

    [Fact]
    public async Task UserViewsPantryProjection_WithShortHorizon_ShouldNotReportDistantRunOut()
    {
        // Arrange - Runs out in 30 days, but the user is looking 7 days ahead
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 7m);

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(7)).Single();

        // Assert
        Assert.Null(summary.RunOutDate);
    }

    [Fact]
    public async Task UserViewsPantryProjection_ForAlreadyEmptyItem_ShouldReportZeroDaysRemaining()
    {
        // Arrange - Ran out before today
        await CreateItemAsync("Protein Shakes", 5m, consumptionQuantity: 7m,
            countedOn: DateTime.UtcNow.Date.AddDays(-30));

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(90)).Single();

        // Assert - "Out now", never a negative day count
        Assert.Equal(DateTime.UtcNow.Date, summary.RunOutDate);
        Assert.Equal(0, summary.DaysUntilRunOut);
    }

    [Fact]
    public async Task UserViewsPantryProjection_WithOldCount_ShouldSeeStalenessFlag()
    {
        // Arrange - Counted 45 days ago
        await CreateItemAsync("Protein Shakes", 100m, consumptionQuantity: 7m,
            countedOn: DateTime.UtcNow.Date.AddDays(-45));

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(90)).Single();

        // Assert - A decayed number this old is an assumption, and must be shown as one
        Assert.True(summary.IsStale);
    }

    [Fact]
    public async Task UserViewsPantryProjection_WithFreshCount_ShouldNotSeeStalenessFlag()
    {
        // Arrange
        await CreateItemAsync("Protein Shakes", 100m, consumptionQuantity: 7m);

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(90)).Single();

        // Assert
        Assert.False(summary.IsStale);
    }

    [Fact]
    public async Task UserViewsSingleItemProjection_ShouldGetThatItemsOutlook()
    {
        // Arrange
        var item = await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 7m);

        // Act
        var summary = await _projectionService.GetItemDepletionAsync(item.Id, 90);

        // Assert
        Assert.NotNull(summary);
        Assert.Equal(item.Id, summary!.PantryItemId);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(30), summary.RunOutDate);
    }

    [Fact]
    public async Task UserViewsSingleItemProjection_ForMissingItem_ShouldGetNull()
    {
        Assert.Null(await _projectionService.GetItemDepletionAsync(9999));
    }

    [Fact]
    public async Task UserViewsShoppingShortlist_ShouldSeeOnlyItemsRunningOutSoon()
    {
        // Arrange
        await CreateItemAsync("Pepsi Zero", 10m, consumptionQuantity: 14m);       // 5 days
        await CreateItemAsync("Protein Shakes", 300m, consumptionQuantity: 7m);   // ~300 days
        await CreateItemAsync("Canned Beans", 12m, consumptionQuantity: null);    // never

        // Act
        var shortlist = (await _projectionService.GetItemsRunningOutAsync(14)).ToList();

        // Assert - Only the thing that actually needs buying
        Assert.Single(shortlist);
        Assert.Equal("Pepsi Zero", shortlist[0].Name);
    }

    [Fact]
    public async Task UserViewsProjection_ShouldSeeDailyRateAndUnitForDisplay()
    {
        // Arrange
        await CreateItemAsync("Protein Shakes", 30m, consumptionQuantity: 7m);

        // Act
        var summary = (await _projectionService.GetDepletionProjectionAsync(90)).Single();

        // Assert - The page shows "1/day" alongside the run-out date
        Assert.Equal(1m, summary.DailyConsumptionRate);
        Assert.Equal("each", summary.Unit);
        Assert.Equal("Grocery", summary.StoreSection);
    }

    [Fact]
    public async Task UserViewsEmptyPantry_ShouldGetEmptyProjection()
    {
        Assert.Empty(await _projectionService.GetDepletionProjectionAsync(90));
    }
}
