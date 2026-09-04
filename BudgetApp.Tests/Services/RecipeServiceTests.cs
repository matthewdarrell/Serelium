using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for RecipeService following user-centric testing philosophy.
/// Tests model real-world behavior: writing down a recipe and seeing what it costs to make.
/// </summary>
public class RecipeServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly RecipeService _recipeService;
    private readonly PantryService _pantryService;

    public RecipeServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _recipeService = new RecipeService(_unitOfWork);
        _pantryService = new PantryService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<PantryItem> CreatePantryItemAsync(
        string name, string unit = "each", decimal packSize = 1m, decimal price = 1m)
    {
        return await _pantryService.CreatePantryItemAsync(new PantryItem
        {
            Name = name,
            Unit = unit,
            PurchasePackSize = packSize,
            EstimatedPrice = price
        });
    }

    private async Task<Recipe> CreateRecipeAsync(string name = "Chicken Tacos", decimal servings = 4m)
    {
        return await _recipeService.CreateRecipeAsync(new Recipe
        {
            Name = name,
            EnteredForServings = servings,
            Description = string.Empty,
            Instructions = string.Empty
        });
    }

    private async Task<RecipeIngredient> AddIngredientAsync(
        int recipeId, int pantryItemId, decimal quantity, bool isOptional = false)
    {
        return await _recipeService.AddIngredientAsync(new RecipeIngredient
        {
            RecipeId = recipeId,
            PantryItemId = pantryItemId,
            Quantity = quantity,
            IsOptional = isOptional
        });
    }

    #endregion

    #region Creating recipes

    [Fact]
    public async Task UserCreatesRecipe_WithValidData_ShouldSucceed()
    {
        // Arrange & Act
        var recipe = await CreateRecipeAsync("Chicken Tacos", 4m);

        // Assert
        Assert.True(recipe.Id > 0);
        Assert.True(recipe.IsActive);
        Assert.Equal(4m, recipe.EnteredForServings);
        Assert.Equal(DateTimeKind.Utc, recipe.CreatedDate.Kind);
    }

    [Fact]
    public async Task UserCreatesRecipe_WithNoName_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRecipeAsync("   "));
        Assert.Contains("name is required", ex.Message);
    }

    [Fact]
    public async Task UserCreatesRecipe_WithZeroServings_ShouldBeRejected()
    {
        // Act & Assert - EnteredForServings divides every scaled quantity and the per-serving cost
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRecipeAsync("Soup", 0m));
        Assert.Contains("servings must be greater than zero", ex.Message);
    }

    [Fact]
    public async Task UserCreatesRecipe_WithNegativeServings_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRecipeAsync("Soup", -2m));
    }

    [Fact]
    public async Task UserCreatesRecipe_WithDuplicateName_ShouldBeRejected()
    {
        await CreateRecipeAsync("Chili");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRecipeAsync("Chili"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UserCreatesRecipe_WithNegativePrepTime_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _recipeService.CreateRecipeAsync(new Recipe { Name = "Soup", EnteredForServings = 2m, PrepMinutes = -5 }));
        Assert.Contains("cannot be negative", ex.Message);
    }

    [Fact]
    public async Task UserCreatesRecipe_WithIngredientsInOneGo_ShouldSaveThemAll()
    {
        // Arrange - The recipe editor commits the whole graph at once
        var chicken = await CreatePantryItemAsync("Chicken", "lb", 1m, 4.29m);
        var tortillas = await CreatePantryItemAsync("Tortillas", "each", 10m, 3.00m);

        // Act
        var recipe = await _recipeService.CreateRecipeAsync(new Recipe
        {
            Name = "Chicken Tacos",
            EnteredForServings = 4m,
            Ingredients = new List<RecipeIngredient>
            {
                new() { PantryItemId = chicken.Id, Quantity = 1m },
                new() { PantryItemId = tortillas.Id, Quantity = 8m }
            }
        });

        // Assert - Lines pick up the database-assigned RecipeId, not the caller's placeholder
        var hydrated = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Equal(2, hydrated!.Ingredients.Count);
        Assert.All(hydrated.Ingredients, i => Assert.Equal(recipe.Id, i.RecipeId));
    }

    #endregion

    #region Ingredient lines

    [Fact]
    public async Task UserAddsIngredient_ShouldAttachItToTheRecipe()
    {
        // Arrange
        var item = await CreatePantryItemAsync("Rice", "cup", 20m, 4.00m);
        var recipe = await CreateRecipeAsync();

        // Act
        var ingredient = await AddIngredientAsync(recipe.Id, item.Id, 2m);

        // Assert
        Assert.True(ingredient.Id > 0);
        Assert.True(ingredient.IsActive);
        Assert.Equal(2m, ingredient.Quantity);
    }

    [Fact]
    public async Task UserAddsIngredient_WithZeroQuantity_ShouldBeRejected()
    {
        var item = await CreatePantryItemAsync("Rice");
        var recipe = await CreateRecipeAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddIngredientAsync(recipe.Id, item.Id, 0m));
        Assert.Contains("quantity must be greater than zero", ex.Message);
    }

    [Fact]
    public async Task UserAddsIngredient_WithNegativeQuantity_ShouldBeRejected()
    {
        var item = await CreatePantryItemAsync("Rice");
        var recipe = await CreateRecipeAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddIngredientAsync(recipe.Id, item.Id, -1m));
    }

    [Fact]
    public async Task UserAddsIngredient_ForMissingPantryItem_ShouldBeRejected()
    {
        var recipe = await CreateRecipeAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddIngredientAsync(recipe.Id, 9999, 1m));
        Assert.Contains("Pantry item with ID 9999 not found", ex.Message);
    }

    [Fact]
    public async Task UserAddsIngredient_ToMissingRecipe_ShouldBeRejected()
    {
        var item = await CreatePantryItemAsync("Rice");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddIngredientAsync(9999, item.Id, 1m));
        Assert.Contains("Recipe with ID 9999 not found", ex.Message);
    }

    [Fact]
    public async Task UserAddsSamePantryItemTwice_ShouldBeAllowedAsTwoLines()
    {
        // Arrange - "1 cup flour for the dough plus 2 tbsp for dusting" is a legitimate recipe
        var flour = await CreatePantryItemAsync("Flour", "cup", 76m, 3.80m);
        var recipe = await CreateRecipeAsync("Bread", 1m);

        // Act
        await AddIngredientAsync(recipe.Id, flour.Id, 3m);
        await AddIngredientAsync(recipe.Id, flour.Id, 0.125m);

        // Assert - Both lines survive, and cost sums them
        var hydrated = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Equal(2, hydrated!.Ingredients.Count);
    }

    [Fact]
    public async Task UserEditsIngredient_ShouldPersistTheNewQuantity()
    {
        // Arrange
        var item = await CreatePantryItemAsync("Rice", "cup", 20m, 4.00m);
        var recipe = await CreateRecipeAsync();
        var ingredient = await AddIngredientAsync(recipe.Id, item.Id, 2m);

        // Act
        ingredient.Quantity = 3m;
        var updated = await _recipeService.UpdateIngredientAsync(ingredient);

        // Assert
        Assert.Equal(3m, updated.Quantity);
        Assert.NotNull(updated.UpdatedDate);
    }

    [Fact]
    public async Task UserEditsMissingIngredient_ShouldBeRejected()
    {
        var item = await CreatePantryItemAsync("Rice");
        var recipe = await CreateRecipeAsync();

        var ghost = new RecipeIngredient
        { Id = 9999, RecipeId = recipe.Id, PantryItemId = item.Id, Quantity = 1m };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _recipeService.UpdateIngredientAsync(ghost));
    }

    [Fact]
    public async Task UserRemovesIngredient_ShouldDetachItFromTheRecipe()
    {
        // Arrange
        var item = await CreatePantryItemAsync("Rice");
        var recipe = await CreateRecipeAsync();
        var ingredient = await AddIngredientAsync(recipe.Id, item.Id, 2m);

        // Act
        await _recipeService.RemoveIngredientAsync(ingredient.Id);

        // Assert
        var hydrated = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Empty(hydrated!.Ingredients);
    }

    [Fact]
    public async Task UserRemovesMissingIngredient_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _recipeService.RemoveIngredientAsync(9999));
    }

    [Fact]
    public async Task UserSavesEditedRecipe_ShouldReplaceAllIngredientLines()
    {
        // Arrange - The editor edits lines in-memory then commits them wholesale
        var chicken = await CreatePantryItemAsync("Chicken", "lb", 1m, 4.29m);
        var rice = await CreatePantryItemAsync("Rice", "cup", 20m, 4.00m);
        var recipe = await CreateRecipeAsync();
        await AddIngredientAsync(recipe.Id, chicken.Id, 1m);

        // Act - User swaps chicken for rice
        await _recipeService.ReplaceIngredientsAsync(recipe.Id, new List<RecipeIngredient>
        {
            new() { PantryItemId = rice.Id, Quantity = 2m }
        });

        // Assert
        var hydrated = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Single(hydrated!.Ingredients);
        Assert.Equal(rice.Id, hydrated.Ingredients.First().PantryItemId);
    }

    [Fact]
    public async Task UserSavesEditedRecipe_ShouldAssignSequentialSortOrder()
    {
        // Arrange
        var a = await CreatePantryItemAsync("A");
        var b = await CreatePantryItemAsync("B");
        var recipe = await CreateRecipeAsync();

        // Act
        await _recipeService.ReplaceIngredientsAsync(recipe.Id, new List<RecipeIngredient>
        {
            new() { PantryItemId = a.Id, Quantity = 1m },
            new() { PantryItemId = b.Id, Quantity = 2m }
        });

        // Assert - Display order follows the order the user arranged them in
        var hydrated = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Equal(new[] { 0, 1 }, hydrated!.Ingredients.OrderBy(i => i.SortOrder).Select(i => i.SortOrder));
    }

    [Fact]
    public async Task UserSavesEditedRecipe_WithOneBadLine_ShouldLeaveExistingLinesIntact()
    {
        // Arrange - A recipe that already has a good ingredient
        var chicken = await CreatePantryItemAsync("Chicken", "lb", 1m, 4.29m);
        var recipe = await CreateRecipeAsync();
        await AddIngredientAsync(recipe.Id, chicken.Id, 1m);

        // Act - Save a set containing an invalid line
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _recipeService.ReplaceIngredientsAsync(recipe.Id, new List<RecipeIngredient>
            {
                new() { PantryItemId = chicken.Id, Quantity = 2m },
                new() { PantryItemId = chicken.Id, Quantity = 0m }   // invalid
            }));

        // Assert - Validation runs before any deletion, so the recipe is not left gutted
        var hydrated = await _recipeService.GetRecipeWithIngredientsAsync(recipe.Id);
        Assert.Single(hydrated!.Ingredients);
        Assert.Equal(1m, hydrated.Ingredients.First().Quantity);
    }

    [Fact]
    public async Task UserSavesIngredientsForMissingRecipe_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _recipeService.ReplaceIngredientsAsync(9999, new List<RecipeIngredient>()));
    }

    #endregion

    #region Cost

    [Fact]
    public async Task UserViewsRecipeCost_ShouldSeeCostPerServing()
    {
        // Arrange - Chicken $4.29/lb, tortillas $3.00 per pack of 10 ($0.30 each)
        var chicken = await CreatePantryItemAsync("Chicken", "lb", 1m, 4.29m);
        var tortillas = await CreatePantryItemAsync("Tortillas", "each", 10m, 3.00m);
        var recipe = await CreateRecipeAsync("Chicken Tacos", 4m);
        await AddIngredientAsync(recipe.Id, chicken.Id, 1m);      // $4.29
        await AddIngredientAsync(recipe.Id, tortillas.Id, 8m);    // $2.40

        // Act
        var costPerServing = await _recipeService.GetCostPerServingAsync(recipe.Id);

        // Assert - ($4.29 + $2.40) / 4 servings
        Assert.Equal(1.6725m, costPerServing);
    }

    [Fact]
    public async Task UserViewsRecipeCost_ShouldExcludeOptionalIngredients()
    {
        // Arrange - "To taste" spices don't scale and aren't bought per recipe
        var chicken = await CreatePantryItemAsync("Chicken", "lb", 1m, 4.00m);
        var cumin = await CreatePantryItemAsync("Cumin", "tsp", 1m, 0.50m);
        var recipe = await CreateRecipeAsync("Tacos", 2m);
        await AddIngredientAsync(recipe.Id, chicken.Id, 1m);
        await AddIngredientAsync(recipe.Id, cumin.Id, 2m, isOptional: true);

        // Act
        var costPerServing = await _recipeService.GetCostPerServingAsync(recipe.Id);

        // Assert - $4.00 / 2, with the cumin excluded
        Assert.Equal(2.00m, costPerServing);
    }

    [Fact]
    public async Task UserViewsRecipeCost_WithDuplicateLinesForSameItem_ShouldSumThem()
    {
        // Arrange - Flour appears twice; $3.80 for 76 cups = $0.05/cup
        var flour = await CreatePantryItemAsync("Flour", "cup", 76m, 3.80m);
        var recipe = await CreateRecipeAsync("Bread", 1m);
        await AddIngredientAsync(recipe.Id, flour.Id, 3m);    // $0.15
        await AddIngredientAsync(recipe.Id, flour.Id, 1m);    // $0.05

        // Act
        var costPerServing = await _recipeService.GetCostPerServingAsync(recipe.Id);

        // Assert
        Assert.Equal(0.20m, costPerServing);
    }

    [Fact]
    public async Task UserViewsCostOfRecipeWithNoIngredients_ShouldSeeZero()
    {
        var recipe = await CreateRecipeAsync();
        Assert.Equal(0m, await _recipeService.GetCostPerServingAsync(recipe.Id));
    }

    [Fact]
    public async Task UserViewsCostOfMissingRecipe_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _recipeService.GetCostPerServingAsync(9999));
    }

    #endregion

    #region Updating and deleting

    [Fact]
    public async Task UserUpdatesRecipe_ShouldPersistChanges()
    {
        // Arrange
        var recipe = await CreateRecipeAsync("Tacos", 4m);

        // Act
        recipe.Name = "Chicken Tacos";
        recipe.EnteredForServings = 6m;
        var updated = await _recipeService.UpdateRecipeAsync(recipe);

        // Assert
        Assert.Equal("Chicken Tacos", updated.Name);
        Assert.Equal(6m, updated.EnteredForServings);
        Assert.NotNull(updated.UpdatedDate);
    }

    [Fact]
    public async Task UserUpdatesRecipe_KeepingItsOwnName_ShouldSucceed()
    {
        var recipe = await CreateRecipeAsync("Tacos", 4m);
        recipe.EnteredForServings = 8m;

        var updated = await _recipeService.UpdateRecipeAsync(recipe);
        Assert.Equal(8m, updated.EnteredForServings);
    }

    [Fact]
    public async Task UserUpdatesRecipe_ToDuplicateName_ShouldBeRejected()
    {
        await CreateRecipeAsync("Tacos");
        var chili = await CreateRecipeAsync("Chili");

        chili.Name = "Tacos";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _recipeService.UpdateRecipeAsync(chili));
    }

    [Fact]
    public async Task UserUpdatesMissingRecipe_ShouldBeRejected()
    {
        var ghost = new Recipe { Id = 9999, Name = "Ghost", EnteredForServings = 1m };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _recipeService.UpdateRecipeAsync(ghost));
    }

    [Fact]
    public async Task UserDeletesRecipe_ShouldCascadeItsIngredientLines()
    {
        // Arrange
        var item = await CreatePantryItemAsync("Rice");
        var recipe = await CreateRecipeAsync();
        await AddIngredientAsync(recipe.Id, item.Id, 2m);

        // Act
        await _recipeService.DeleteRecipeAsync(recipe.Id);

        // Assert - The recipe is gone and took its lines with it, but the pantry item survives
        Assert.Null(await _recipeService.GetRecipeByIdAsync(recipe.Id));
        Assert.NotNull(await _pantryService.GetPantryItemByIdAsync(item.Id));
    }

    [Fact]
    public async Task UserDeletesMissingRecipe_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _recipeService.DeleteRecipeAsync(9999));
    }

    #endregion

    #region Reading

    [Fact]
    public async Task UserViewsRecipes_ShouldSeeOnlyActiveOnesInGetActive()
    {
        // Arrange
        await CreateRecipeAsync("Tacos");
        var retired = await CreateRecipeAsync("Old Casserole");
        retired.IsActive = false;
        await _recipeService.UpdateRecipeAsync(retired);

        // Act & Assert
        Assert.Single(await _recipeService.GetActiveRecipesAsync());
        Assert.Equal(2, (await _recipeService.GetAllRecipesAsync()).Count());
    }

    [Fact]
    public async Task UserViewsRecipeList_ShouldGetIngredientsHydratedForCostDisplay()
    {
        // Arrange
        var item = await CreatePantryItemAsync("Rice", "cup", 20m, 4.00m);
        var recipe = await CreateRecipeAsync();
        await AddIngredientAsync(recipe.Id, item.Id, 2m);

        // Act
        var recipes = (await _recipeService.GetRecipesWithIngredientsAsync()).ToList();

        // Assert - Without hydration the list page would lazy-load per ingredient (N+1)
        Assert.Single(recipes);
        Assert.Single(recipes[0].Ingredients);
        Assert.NotNull(recipes[0].Ingredients.First().PantryItem);
    }

    [Fact]
    public async Task UserLooksUpMissingRecipe_ShouldGetNull()
    {
        Assert.Null(await _recipeService.GetRecipeByIdAsync(9999));
        Assert.Null(await _recipeService.GetRecipeWithIngredientsAsync(9999));
    }

    [Fact]
    public async Task ServiceRejectsNullInput_OnRecipeAndIngredientWrites()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _recipeService.CreateRecipeAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _recipeService.UpdateRecipeAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _recipeService.AddIngredientAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _recipeService.UpdateIngredientAsync(null!));
    }

    #endregion
}
