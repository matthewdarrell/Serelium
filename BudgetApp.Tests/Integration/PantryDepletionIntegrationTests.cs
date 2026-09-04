using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.InMemory.Diagnostics;
using Xunit;

namespace BudgetApp.Tests.Integration;

/// <summary>
/// End-to-end pantry workflows using the real service stack over a shared DbContext.
///
/// These model the scenario the feature was actually built for: packaged items consumed on a
/// schedule (protein shakes, electrolyte packets, soda) where the useful question is "when do I
/// run out?" rather than "what did I spend?".
/// </summary>
public class PantryDepletionIntegrationTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PantryService _pantryService;
    private readonly RecipeService _recipeService;
    private readonly PantryProjectionService _projectionService;
    private readonly HouseholdService _householdService;

    public PantryDepletionIntegrationTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _pantryService = new PantryService(_unitOfWork);
        _recipeService = new RecipeService(_unitOfWork);
        _projectionService = new PantryProjectionService(_unitOfWork);
        _householdService = new HouseholdService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private Task<PantryItem> StockAsync(
        string name, string unit, decimal onHand, decimal packSize, decimal price,
        decimal? perPeriod, string period, string section = "Grocery")
    {
        return _pantryService.CreatePantryItemAsync(new PantryItem
        {
            Name = name,
            Unit = unit,
            StoreSection = section,
            QuantityOnHand = onHand,
            PurchasePackSize = packSize,
            EstimatedPrice = price,
            ConsumptionQuantity = perPeriod,
            ConsumptionFrequency = period
        });
    }

    #endregion

    [Fact]
    public async Task UserStocksRealPantryAndChecksProjection_ShouldSeeEachItemsRunOutDate()
    {
        // Arrange - The real-world set: shakes 6x/week, electrolyte packets 3x/week, soda 2x/day
        await StockAsync("Protein Shakes", "each", onHand: 24m, packSize: 12m, price: 29.99m,
            perPeriod: 6m, period: "Weekly");
        await StockAsync("Liquid IV", "packet", onHand: 12m, packSize: 16m, price: 24.99m,
            perPeriod: 3m, period: "Weekly");
        await StockAsync("Pepsi Zero", "can", onHand: 24m, packSize: 12m, price: 8.49m,
            perPeriod: 2m, period: "Daily");

        // Act
        var projection = (await _projectionService.GetDepletionProjectionAsync(90)).ToList();

        // Assert - Ordered soonest-first, which is what the page needs to surface
        Assert.Equal(3, projection.Count);

        var today = DateTime.UtcNow.Date;

        var soda = projection.Single(p => p.Name == "Pepsi Zero");
        Assert.Equal(today.AddDays(12), soda.RunOutDate);      // 24 / 2 per day

        var shakes = projection.Single(p => p.Name == "Protein Shakes");
        Assert.Equal(today.AddDays(28), shakes.RunOutDate);    // 24 / (6/7 per day)

        var liquidIv = projection.Single(p => p.Name == "Liquid IV");
        Assert.Equal(today.AddDays(28), liquidIv.RunOutDate);  // 12 / (3/7 per day)

        Assert.Equal("Pepsi Zero", projection[0].Name);
    }

    [Fact]
    public async Task UserLetsCountGoStaleThenChecksPantry_ShouldSeeDecayedQuantityNotStoredOne()
    {
        // Arrange - 24 shakes counted three weeks ago, consumed at 7/week
        var shakes = await StockAsync("Protein Shakes", "each", 24m, 12m, 29.99m, 7m, "Weekly");
        await _pantryService.RecountAsync(shakes.Id, 24m, DateTime.UtcNow.Date.AddDays(-21));

        // Act
        var summary = await _projectionService.GetItemDepletionAsync(shakes.Id, 90);

        // Assert - The stored number is still 24, but the user must be shown 3
        Assert.NotNull(summary);
        Assert.Equal(24m, summary!.CountedQuantity);
        Assert.Equal(3m, summary.ProjectedQuantityNow);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(3), summary.RunOutDate);
    }

    [Fact]
    public async Task UserGoesShoppingAndRestocks_ShouldPushOutTheRunOutDate()
    {
        // Arrange - Nearly out: 4 shakes left, 7/week
        var shakes = await StockAsync("Protein Shakes", "each", 4m, 12m, 29.99m, 7m, "Weekly");
        var before = await _projectionService.GetItemDepletionAsync(shakes.Id, 90);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(4), before!.RunOutDate);

        // Act - User buys two 12-packs
        await _pantryService.AddStockAsync(shakes.Id, 24m);

        // Assert - 28 on hand at 1/day
        var after = await _projectionService.GetItemDepletionAsync(shakes.Id, 90);
        Assert.Equal(28m, after!.ProjectedQuantityNow);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(28), after.RunOutDate);
        Assert.False(after.IsStale);
    }

    [Fact]
    public async Task UserRecountsAfterOverestimating_ShouldCorrectTheProjectionImmediately()
    {
        // Arrange - Projection thinks 24 remain, but the shelf actually holds 5
        var shakes = await StockAsync("Protein Shakes", "each", 24m, 12m, 29.99m, 7m, "Weekly");

        // Act - Physical count corrects it
        await _pantryService.RecountAsync(shakes.Id, 5m);

        // Assert - The decay model self-corrects on recount instead of compounding the error
        var summary = await _projectionService.GetItemDepletionAsync(shakes.Id, 90);
        Assert.Equal(5m, summary!.ProjectedQuantityNow);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(5), summary.RunOutDate);
    }

    [Fact]
    public async Task UserChecksShoppingShortlist_ShouldSeeOnlyWhatNeedsBuyingSoon()
    {
        // Arrange - One item nearly out, one well stocked, one never consumed
        await StockAsync("Pepsi Zero", "can", 6m, 12m, 8.49m, 2m, "Daily");            // 3 days
        await StockAsync("Protein Shakes", "each", 200m, 12m, 29.99m, 7m, "Weekly");   // 200 days
        await StockAsync("Canned Beans", "can", 8m, 1m, 1.29m, null, "Weekly");        // never

        // Act
        var shortlist = (await _projectionService.GetItemsRunningOutAsync(14)).ToList();

        // Assert
        Assert.Single(shortlist);
        Assert.Equal("Pepsi Zero", shortlist[0].Name);
        Assert.Equal(3, shortlist[0].DaysUntilRunOut);
    }

    [Fact]
    public async Task UserBuildsFullMealSetup_ShouldGetCostPerServingScaledByHousehold()
    {
        // Arrange - A household and a recipe priced from real pantry items
        await _householdService.CreateMemberAsync(new HouseholdMember { Name = "Matt", DefaultServings = 1.5m });
        await _householdService.CreateMemberAsync(new HouseholdMember { Name = "Sam", DefaultServings = 1m });

        var chicken = await StockAsync("Chicken Breast", "lb", 4m, 1m, 4.29m, null, "Weekly", "Meat");
        var tortillas = await StockAsync("Tortillas", "each", 20m, 10m, 3.00m, null, "Weekly", "Bakery");
        var cumin = await StockAsync("Cumin", "tsp", 40m, 40m, 4.00m, null, "Weekly", "Spices");

        var recipe = await _recipeService.CreateRecipeAsync(new Recipe
        {
            Name = "Chicken Tacos",
            EnteredForServings = 4m,
            Ingredients = new List<RecipeIngredient>
            {
                new() { PantryItemId = chicken.Id, Quantity = 2m },                     // $8.58
                new() { PantryItemId = tortillas.Id, Quantity = 8m },                   // $2.40
                new() { PantryItemId = cumin.Id, Quantity = 2m, IsOptional = true }     // excluded
            }
        });

        // Act
        var costPerServing = await _recipeService.GetCostPerServingAsync(recipe.Id);

        // Assert - ($8.58 + $2.40) / 4 servings, with the "to taste" cumin excluded
        Assert.Equal(2.745m, costPerServing);

        var members = await _householdService.GetActiveMembersAsync();
        var householdServings = members.Sum(m => m.DefaultServings);
        Assert.Equal(2.5m, householdServings);
        Assert.Equal(6.8625m, costPerServing * householdServings);
    }

    [Fact]
    public async Task UserTriesToDeletePantryItemInUse_ShouldBeBlockedAndKeepRecipeIntact()
    {
        // Arrange
        var chicken = await StockAsync("Chicken Breast", "lb", 4m, 1m, 4.29m, null, "Weekly", "Meat");
        var recipe = await _recipeService.CreateRecipeAsync(new Recipe
        {
            Name = "Chicken Tacos",
            EnteredForServings = 4m,
            Ingredients = new List<RecipeIngredient> { new() { PantryItemId = chicken.Id, Quantity = 2m } }
        });

        // Act & Assert - Restrict, so the recipe can't be silently gutted
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pantryService.DeletePantryItemAsync(chicken.Id));
        Assert.Contains("1 recipe ingredient(s)", ex.Message);

        var stillThere = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Single(stillThere!.Ingredients);
        Assert.NotNull(await _pantryService.GetPantryItemByIdAsync(chicken.Id));
    }

    [Fact]
    public async Task UserMarksItemAsStaple_ShouldDropOutOfTheRunOutProjection()
    {
        // Arrange
        var salt = await StockAsync("Salt", "tsp", 200m, 1m, 2.00m, null, "Weekly", "Spices");
        await StockAsync("Protein Shakes", "each", 24m, 12m, 29.99m, 6m, "Weekly");

        // Act - User declares salt always on hand
        salt.IsStaple = true;
        await _pantryService.UpdatePantryItemAsync(salt);

        // Assert - This is what keeps the projection down to the ~20 items that actually matter
        var projection = (await _projectionService.GetDepletionProjectionAsync(90)).ToList();
        Assert.Single(projection);
        Assert.Equal("Protein Shakes", projection[0].Name);
    }

    [Fact]
    public async Task UserStocksItemsWithFractionalPrices_ShouldPreserveDecimalPrecision()
    {
        // Arrange - Pack pricing produces non-terminating unit prices; these must not drift
        var shakes = await StockAsync("Protein Shakes", "each", 24m, 12m, 29.99m, 6m, "Weekly");

        // Act
        var reloaded = await _pantryService.GetPantryItemByIdAsync(shakes.Id);

        // Assert
        Assert.NotNull(reloaded);
        Assert.Equal(29.99m, reloaded!.EstimatedPrice);
        Assert.Equal(29.99m / 12m, reloaded.UnitPrice);
        Assert.Equal(6m / 7m, reloaded.DailyConsumptionRate, precision: 10);
    }
}
