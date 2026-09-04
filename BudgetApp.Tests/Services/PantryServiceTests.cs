using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for PantryService following user-centric testing philosophy.
/// Tests model real-world user behavior: stocking the pantry, pricing items, recording counts.
/// </summary>
public class PantryServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PantryService _pantryService;
    private readonly RecipeService _recipeService;

    public PantryServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _pantryService = new PantryService(_unitOfWork);
        _recipeService = new RecipeService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<PantryItem> CreateItemAsync(
        string name = "Protein Shakes",
        string unit = "each",
        decimal quantityOnHand = 10m,
        decimal packSize = 1m,
        decimal price = 30m,
        decimal? consumptionQuantity = null,
        string? consumptionFrequency = "Weekly",
        bool isStaple = false)
    {
        return await _pantryService.CreatePantryItemAsync(new PantryItem
        {
            Name = name,
            Unit = unit,
            StoreSection = "Grocery",
            QuantityOnHand = quantityOnHand,
            PurchasePackSize = packSize,
            EstimatedPrice = price,
            ConsumptionQuantity = consumptionQuantity,
            ConsumptionFrequency = consumptionFrequency,
            IsStaple = isStaple
        });
    }

    #endregion

    #region Creating items

    [Fact]
    public async Task UserAddsPantryItem_WithValidData_ShouldSucceed()
    {
        // Arrange & Act - User stocks protein shakes
        var item = await CreateItemAsync(name: "Protein Shakes", quantityOnHand: 24m, packSize: 12m, price: 30m);

        // Assert
        Assert.True(item.Id > 0);
        Assert.True(item.IsActive);
        Assert.Equal("Protein Shakes", item.Name);
        Assert.Equal(DateTimeKind.Utc, item.CreatedDate.Kind);
    }

    [Fact]
    public async Task UserAddsPantryItem_ShouldStampCountDateSoDecayStartsImmediately()
    {
        // Arrange & Act
        var item = await CreateItemAsync(quantityOnHand: 24m);

        // Assert - Without a count date the first projection would fall back to CreatedDate;
        // stamping it on create makes the starting point explicit.
        Assert.NotNull(item.LastCountedDate);
        Assert.Equal(DateTime.UtcNow.Date, item.LastCountedDate!.Value.Date);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithNoName_ShouldBeRejected()
    {
        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(name: "   "));
        Assert.Contains("name is required", ex.Message);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithNoUnit_ShouldBeRejected()
    {
        // Act & Assert - Without a unit, recipe quantities have no meaning
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(unit: ""));
        Assert.Contains("unit is required", ex.Message);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithZeroPackSize_ShouldBeRejected()
    {
        // Act & Assert - PurchasePackSize divides EstimatedPrice to derive UnitPrice
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(packSize: 0m));
        Assert.Contains("pack size must be greater than zero", ex.Message);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithNegativePackSize_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateItemAsync(packSize: -5m));
    }

    [Fact]
    public async Task UserAddsPantryItem_WithNegativePrice_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(price: -1m));
        Assert.Contains("price cannot be negative", ex.Message);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithNegativeConsumption_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(consumptionQuantity: -3m));
        Assert.Contains("Consumption quantity cannot be negative", ex.Message);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithDuplicateName_ShouldBeRejected()
    {
        // Arrange
        await CreateItemAsync(name: "Liquid IV");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(name: "Liquid IV"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UserAddsPantryItem_WithDuplicateNameDifferentCasing_ShouldBeRejected()
    {
        // Arrange - Letting both exist would split the on-hand count across two rows
        await CreateItemAsync(name: "Pepsi Zero");

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateItemAsync(name: "pepsi zero"));
    }

    [Fact]
    public async Task UserAddsStapleWithConsumptionRate_ShouldBeRejectedAsContradictory()
    {
        // Act & Assert - "Always on hand" and "consumed at a known rate" cannot both be true;
        // silently letting IsStaple win would discard the rate the user just entered.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateItemAsync(isStaple: true, consumptionQuantity: 5m));
        Assert.Contains("staple item cannot also have a standing consumption rate", ex.Message);
    }

    [Fact]
    public async Task UserAddsStapleWithoutConsumptionRate_ShouldSucceed()
    {
        // Arrange & Act - Salt: always on hand, no rate
        var item = await CreateItemAsync(name: "Salt", isStaple: true, consumptionQuantity: null);

        // Assert
        Assert.True(item.IsStaple);
        Assert.Null(item.ConsumptionQuantity);
    }

    [Fact]
    public async Task UserAddsItemWithoutConsumption_ShouldNotRetainAStrayFrequency()
    {
        // Arrange & Act - Frequency with no quantity behind it is meaningless
        var item = await CreateItemAsync(consumptionQuantity: null, consumptionFrequency: "Weekly");

        // Assert - "No standing consumption" is stored as exactly one state
        Assert.Null(item.ConsumptionQuantity);
        Assert.Null(item.ConsumptionFrequency);
        Assert.Equal(0m, item.DailyConsumptionRate);
    }

    #endregion

    #region Unit price and consumption rate

    [Fact]
    public async Task UserPricesItemSoldSingly_ShouldSeeUnitPriceEqualPackPrice()
    {
        // Arrange & Act - Pack size 1 means unit price is the pack price
        var item = await CreateItemAsync(packSize: 1m, price: 4.99m);

        // Assert
        Assert.Equal(4.99m, item.UnitPrice);
    }

    [Fact]
    public async Task UserPricesFlourByTheBag_ShouldSeeDerivedPerCupPrice()
    {
        // Arrange & Act - A 5 lb bag is ~76 cups at $3.80
        var item = await CreateItemAsync(name: "Flour", unit: "cup", packSize: 76m, price: 3.80m);

        // Assert - The one real conversion is answered once, here
        Assert.Equal(0.05m, item.UnitPrice);
    }

    [Theory]
    [InlineData(7, "Weekly", null, 1.0)]      // 7/week is exactly 1/day
    [InlineData(2, "Daily", null, 2.0)]       // 2/day
    [InlineData(1, "Weekly", 2, 1.0 / 14)]    // every 2 weeks
    [InlineData(6, "Weekly", null, 6.0 / 7)]  // the real protein-shake case
    public async Task UserSetsConsumptionRate_ShouldGetCorrectDailyRate(
        double quantity, string frequency, int? interval, double expectedDailyRate)
    {
        // Arrange & Act
        var item = await _pantryService.CreatePantryItemAsync(new PantryItem
        {
            Name = $"Item {quantity}{frequency}{interval}",
            Unit = "each",
            PurchasePackSize = 1m,
            ConsumptionQuantity = (decimal)quantity,
            ConsumptionFrequency = frequency,
            ConsumptionInterval = interval
        });

        // Assert
        Assert.Equal((decimal)expectedDailyRate, item.DailyConsumptionRate, precision: 6);
    }

    [Fact]
    public async Task UserSetsConsumptionWithoutFrequency_ShouldDefaultToWeekly()
    {
        // Arrange & Act - A quantity with no unit of time defaults rather than silently reading as daily
        var item = await _pantryService.CreatePantryItemAsync(new PantryItem
        {
            Name = "Bars",
            Unit = "each",
            PurchasePackSize = 1m,
            ConsumptionQuantity = 7m,
            ConsumptionFrequency = null
        });

        // Assert
        Assert.Equal("Weekly", item.ConsumptionFrequency);
        Assert.Equal(1m, item.DailyConsumptionRate);
    }

    [Fact]
    public async Task UserSetsConsumptionIntervalOfZero_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.CreatePantryItemAsync(new PantryItem
            {
                Name = "Bars",
                Unit = "each",
                PurchasePackSize = 1m,
                ConsumptionQuantity = 3m,
                ConsumptionFrequency = "Weekly",
                ConsumptionInterval = 0
            }));
        Assert.Contains("interval must be greater than zero", ex.Message);
    }

    #endregion

    #region Recounting

    [Fact]
    public async Task UserRecountsPantryItem_ShouldSetQuantityAndDateTogether()
    {
        // Arrange - An item counted long ago
        var item = await CreateItemAsync(quantityOnHand: 24m, consumptionQuantity: 7m);
        await _pantryService.RecountAsync(item.Id, 24m, DateTime.UtcNow.AddDays(-20));

        // Act - User physically counts and finds 9 left
        var recounted = await _pantryService.RecountAsync(item.Id, 9m);

        // Assert - Quantity AND date must move together, or the new count would be re-decayed
        // from the old date and read far too low.
        Assert.Equal(9m, recounted.QuantityOnHand);
        Assert.Equal(DateTime.UtcNow.Date, recounted.LastCountedDate!.Value.Date);
    }

    [Fact]
    public async Task UserRecountsPantryItem_ToZero_ShouldBeAllowed()
    {
        // Arrange
        var item = await CreateItemAsync(quantityOnHand: 5m);

        // Act - Running out is a normal thing to record
        var recounted = await _pantryService.RecountAsync(item.Id, 0m);

        // Assert
        Assert.Equal(0m, recounted.QuantityOnHand);
    }

    [Fact]
    public async Task UserRecountsPantryItem_WithNegativeQuantity_ShouldBeRejected()
    {
        // Arrange
        var item = await CreateItemAsync();

        // Act & Assert - You cannot physically count negative stock
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.RecountAsync(item.Id, -1m));
        Assert.Contains("cannot be negative", ex.Message);
    }

    [Fact]
    public async Task UserRecountsMissingItem_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _pantryService.RecountAsync(9999, 5m));
    }

    #endregion

    #region Adding stock (shopping trip)

    [Fact]
    public async Task UserBuysMoreStock_WithFreshCount_ShouldAddToExistingQuantity()
    {
        // Arrange - 4 on hand counted today, no consumption
        var item = await CreateItemAsync(quantityOnHand: 4m, consumptionQuantity: null);

        // Act - User buys 12 more
        var restocked = await _pantryService.AddStockAsync(item.Id, 12m);

        // Assert
        Assert.Equal(16m, restocked.QuantityOnHand);
    }

    [Fact]
    public async Task UserBuysMoreStock_OnTopOfStaleCount_ShouldNotReinflateConsumedStock()
    {
        // Arrange - 30 counted 14 days ago at 1/day, so only 16 really remain
        var item = await CreateItemAsync(quantityOnHand: 30m, consumptionQuantity: 7m);
        await _pantryService.RecountAsync(item.Id, 30m, DateTime.UtcNow.AddDays(-14));

        // Act - User buys 12 more today
        var restocked = await _pantryService.AddStockAsync(item.Id, 12m);

        // Assert - Adding to the raw stored 30 would claim 42; the real figure is 16 + 12 = 28
        Assert.Equal(28m, restocked.QuantityOnHand, precision: 3);
        Assert.Equal(DateTime.UtcNow.Date, restocked.LastCountedDate!.Value.Date);
    }

    [Fact]
    public async Task UserBuysMoreStock_AfterRunningOut_ShouldNotCarryNegativeDebt()
    {
        // Arrange - Ran out 20 days ago (projected quantity is negative)
        var item = await CreateItemAsync(quantityOnHand: 10m, consumptionQuantity: 7m);
        await _pantryService.RecountAsync(item.Id, 10m, DateTime.UtcNow.AddDays(-30));

        // Act - User buys 12
        var restocked = await _pantryService.AddStockAsync(item.Id, 12m);

        // Assert - Negative stock isn't a debt you keep paying off; the shelf now holds 12
        Assert.Equal(12m, restocked.QuantityOnHand);
    }

    [Fact]
    public async Task UserBuysNegativeStock_ShouldBeRejected()
    {
        var item = await CreateItemAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.AddStockAsync(item.Id, -3m));
    }

    [Fact]
    public async Task UserAddsStockToMissingItem_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _pantryService.AddStockAsync(9999, 5m));
    }

    #endregion

    #region Updating and deleting

    [Fact]
    public async Task UserUpdatesPantryItem_ShouldPersistChanges()
    {
        // Arrange
        var item = await CreateItemAsync(name: "Shakes", price: 30m);

        // Act
        item.Name = "Protein Shakes";
        item.EstimatedPrice = 32.50m;
        var updated = await _pantryService.UpdatePantryItemAsync(item);

        // Assert
        Assert.Equal("Protein Shakes", updated.Name);
        Assert.Equal(32.50m, updated.EstimatedPrice);
        Assert.NotNull(updated.UpdatedDate);
    }

    [Fact]
    public async Task UserUpdatesPantryItem_ToDuplicateName_ShouldBeRejected()
    {
        // Arrange
        await CreateItemAsync(name: "Liquid IV");
        var second = await CreateItemAsync(name: "Pepsi Zero");

        // Act & Assert
        second.Name = "Liquid IV";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.UpdatePantryItemAsync(second));
    }

    [Fact]
    public async Task UserUpdatesPantryItem_KeepingItsOwnName_ShouldSucceed()
    {
        // Arrange - The uniqueness check must exclude the row being edited
        var item = await CreateItemAsync(name: "Liquid IV");

        // Act
        item.EstimatedPrice = 24.99m;
        var updated = await _pantryService.UpdatePantryItemAsync(item);

        // Assert
        Assert.Equal(24.99m, updated.EstimatedPrice);
    }

    [Fact]
    public async Task UserUpdatesMissingItem_ShouldBeRejected()
    {
        var ghost = new PantryItem { Id = 9999, Name = "Ghost", Unit = "each", PurchasePackSize = 1m };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.UpdatePantryItemAsync(ghost));
    }

    [Fact]
    public async Task UserDeletesUnusedPantryItem_ShouldSucceed()
    {
        // Arrange
        var item = await CreateItemAsync();

        // Act
        await _pantryService.DeletePantryItemAsync(item.Id);

        // Assert
        Assert.Null(await _pantryService.GetPantryItemByIdAsync(item.Id));
    }

    [Fact]
    public async Task UserDeletesPantryItemUsedByRecipe_ShouldBeBlockedWithUsageCount()
    {
        // Arrange - A recipe depends on this item
        var item = await CreateItemAsync(name: "Chicken", unit: "lb");
        var recipe = await _recipeService.CreateRecipeAsync(new Recipe { Name = "Tacos", EnteredForServings = 4m });
        await _recipeService.AddIngredientAsync(new RecipeIngredient
        {
            RecipeId = recipe.Id,
            PantryItemId = item.Id,
            Quantity = 1m
        });

        // Act & Assert - Cascading would silently gut the recipe
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.DeletePantryItemAsync(item.Id));
        Assert.Contains("1 recipe ingredient(s)", ex.Message);
        Assert.False(await _pantryService.CanDeletePantryItemAsync(item.Id));
        Assert.Equal(1, await _pantryService.GetUsageCountAsync(item.Id));
    }

    #endregion

    #region Reading

    [Fact]
    public async Task UserViewsPantry_ShouldSeeOnlyActiveItemsInGetActive()
    {
        // Arrange
        await CreateItemAsync(name: "Active Item");
        var inactive = await CreateItemAsync(name: "Retired Item");
        inactive.IsActive = false;
        await _pantryService.UpdatePantryItemAsync(inactive);

        // Act
        var active = await _pantryService.GetActivePantryItemsAsync();
        var all = await _pantryService.GetAllPantryItemsAsync();

        // Assert
        Assert.Single(active);
        Assert.Equal(2, all.Count());
    }

    [Fact]
    public async Task UserViewsPantry_ShouldSeeItemsGroupedByStoreSectionOrder()
    {
        // Arrange
        await _pantryService.CreatePantryItemAsync(new PantryItem
        { Name = "Milk", Unit = "gal", StoreSection = "Dairy", PurchasePackSize = 1m });
        await _pantryService.CreatePantryItemAsync(new PantryItem
        { Name = "Apples", Unit = "each", StoreSection = "Produce", PurchasePackSize = 1m });

        // Act
        var items = (await _pantryService.GetActivePantryItemsAsync()).ToList();

        // Assert - Ordered by store section so the grocery list walks the store in order
        Assert.Equal("Dairy", items.First().StoreSection);
    }

    [Fact]
    public async Task UserLooksUpMissingItem_ShouldGetNull()
    {
        Assert.Null(await _pantryService.GetPantryItemByIdAsync(9999));
    }

    [Fact]
    public async Task ServiceRejectsNullItem_OnCreateAndUpdate()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _pantryService.CreatePantryItemAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _pantryService.UpdatePantryItemAsync(null!));
    }

    #endregion
}
