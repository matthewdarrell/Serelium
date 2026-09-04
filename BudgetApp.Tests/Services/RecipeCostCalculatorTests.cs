using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for RecipeCostCalculator following user-centric testing philosophy.
/// Tests model what the recipe editor shows the user: what this dish costs to make.
/// </summary>
public class RecipeCostCalculatorTests
{
    #region Helper Methods

    private static PantryItem Item(string name, decimal packSize, decimal price) => new()
    {
        Id = Math.Abs(name.GetHashCode() % 10000) + 1,
        Name = name,
        Unit = "each",
        PurchasePackSize = packSize,
        EstimatedPrice = price,
        IsActive = true
    };

    private static Recipe RecipeWith(decimal enteredForServings, params (PantryItem item, decimal qty, bool optional)[] lines)
    {
        var recipe = new Recipe { Id = 1, Name = "Test", EnteredForServings = enteredForServings };

        foreach (var (item, qty, optional) in lines)
        {
            recipe.Ingredients.Add(new RecipeIngredient
            {
                RecipeId = 1,
                PantryItemId = item.Id,
                PantryItem = item,
                Quantity = qty,
                IsOptional = optional,
                IsActive = true
            });
        }

        return recipe;
    }

    #endregion

    [Fact]
    public void UserViewsRecipe_WithSimpleIngredients_ShouldSeeTotalCost()
    {
        // Arrange - Chicken $4.29/lb (pack 1), tortillas $3.00 per 10
        var recipe = RecipeWith(4m,
            (Item("Chicken", 1m, 4.29m), 1m, false),
            (Item("Tortillas", 10m, 3.00m), 8m, false));

        // Act & Assert - $4.29 + $2.40
        Assert.Equal(6.69m, RecipeCostCalculator.CalculateTotalCost(recipe));
    }

    [Fact]
    public void UserViewsRecipe_ShouldSeeCostPerServing()
    {
        // Arrange
        var recipe = RecipeWith(4m, (Item("Chicken", 1m, 4.00m), 1m, false));

        // Act & Assert
        Assert.Equal(1.00m, RecipeCostCalculator.CalculateCostPerServing(recipe));
    }

    [Fact]
    public void UserViewsRecipe_WithOptionalSpices_ShouldExcludeThemFromCost()
    {
        // Arrange - "To taste" items are the escape hatch for things that don't scale
        var recipe = RecipeWith(2m,
            (Item("Chicken", 1m, 4.00m), 1m, false),
            (Item("Cumin", 1m, 0.50m), 2m, true));

        // Act & Assert - Only the chicken counts
        Assert.Equal(4.00m, RecipeCostCalculator.CalculateTotalCost(recipe));
    }

    [Fact]
    public void UserViewsRecipe_WithInactiveLine_ShouldExcludeIt()
    {
        // Arrange
        var recipe = RecipeWith(1m, (Item("Chicken", 1m, 4.00m), 1m, false));
        recipe.Ingredients.First().IsActive = false;

        // Act & Assert
        Assert.Equal(0m, RecipeCostCalculator.CalculateTotalCost(recipe));
    }

    [Fact]
    public void UserViewsRecipe_WithBulkPackPricing_ShouldDeriveTheUnitCost()
    {
        // Arrange - A 5 lb bag of flour is ~76 cups at $3.80, so $0.05/cup
        var recipe = RecipeWith(1m, (Item("Flour", 76m, 3.80m), 3m, false));

        // Act & Assert
        Assert.Equal(0.15m, RecipeCostCalculator.CalculateTotalCost(recipe));
    }

    [Fact]
    public void UserViewsRecipe_WithNoIngredients_ShouldSeeZero()
    {
        var recipe = RecipeWith(4m);
        Assert.Equal(0m, RecipeCostCalculator.CalculateTotalCost(recipe));
        Assert.Equal(0m, RecipeCostCalculator.CalculateCostPerServing(recipe));
    }

    [Fact]
    public void UserViewsRecipe_WithZeroServings_ShouldSeeZeroRatherThanDivideByZero()
    {
        // Arrange - The service rejects this on write; this guards rows predating validation
        var recipe = RecipeWith(0m, (Item("Chicken", 1m, 4.00m), 1m, false));

        // Act & Assert
        Assert.Equal(0m, RecipeCostCalculator.CalculateCostPerServing(recipe));
    }

    [Fact]
    public void UserViewsRecipe_WithMissingPantryItemOnALine_ShouldUnderstateNotThrow()
    {
        // Arrange - A partially-hydrated graph should degrade, not crash the page
        var recipe = new Recipe { Id = 1, Name = "Test", EnteredForServings = 1m };
        recipe.Ingredients.Add(new RecipeIngredient { Quantity = 2m, IsActive = true, PantryItem = null! });

        // Act & Assert
        Assert.Equal(0m, RecipeCostCalculator.CalculateTotalCost(recipe));
    }

    [Fact]
    public void UserScalesRecipeToMoreDiners_ShouldScaleCostProportionally()
    {
        // Arrange - Recipe entered for 4, cooking for 6
        var recipe = RecipeWith(4m, (Item("Chicken", 1m, 8.00m), 1m, false));

        // Act & Assert - $8.00 for 4 = $2/serving, x6 = $12
        Assert.Equal(12.00m, RecipeCostCalculator.CalculateCostForServings(recipe, 6m));
    }

    [Fact]
    public void UserScalesRecipeToZeroDiners_ShouldCostNothing()
    {
        var recipe = RecipeWith(4m, (Item("Chicken", 1m, 8.00m), 1m, false));
        Assert.Equal(0m, RecipeCostCalculator.CalculateCostForServings(recipe, 0m));
    }

    [Fact]
    public void MealPlanAsksHowMuchOfAnItemIsNeeded_ShouldScaleByHeadcount()
    {
        // Arrange - 2 lb chicken feeds 4; cooking for 2
        var chicken = Item("Chicken", 1m, 4.00m);
        var recipe = RecipeWith(4m, (chicken, 2m, false));

        // Act & Assert - Half the recipe
        Assert.Equal(1m, RecipeCostCalculator.CalculateQuantityNeeded(recipe, chicken.Id, 2m));
    }

    [Fact]
    public void MealPlanAsksHowMuchOfAnItemIsNeeded_WithDuplicateLines_ShouldSumThem()
    {
        // Arrange - "1 cup flour for the dough plus 2 tbsp for dusting"
        var flour = Item("Flour", 76m, 3.80m);
        var recipe = RecipeWith(1m, (flour, 3m, false), (flour, 1m, false));

        // Act & Assert
        Assert.Equal(4m, RecipeCostCalculator.CalculateQuantityNeeded(recipe, flour.Id, 1m));
    }

    [Fact]
    public void MealPlanAsksHowMuchOfAnItemIsNeeded_ShouldIgnoreOptionalLines()
    {
        // Arrange
        var cumin = Item("Cumin", 1m, 0.50m);
        var recipe = RecipeWith(1m, (cumin, 2m, true));

        // Act & Assert - Optional items are never put on the shopping list
        Assert.Equal(0m, RecipeCostCalculator.CalculateQuantityNeeded(recipe, cumin.Id, 1m));
    }

    [Fact]
    public void MealPlanAsksHowMuchOfAnUnusedItemIsNeeded_ShouldBeZero()
    {
        var chicken = Item("Chicken", 1m, 4.00m);
        var recipe = RecipeWith(4m, (chicken, 2m, false));

        Assert.Equal(0m, RecipeCostCalculator.CalculateQuantityNeeded(recipe, pantryItemId: 98765, servings: 4m));
    }

    [Fact]
    public void CalculatorRejectsNullRecipe_OnEveryEntryPoint()
    {
        Assert.Throws<ArgumentNullException>(() => RecipeCostCalculator.CalculateTotalCost(null!));
        Assert.Throws<ArgumentNullException>(() => RecipeCostCalculator.CalculateCostPerServing(null!));
        Assert.Throws<ArgumentNullException>(() => RecipeCostCalculator.CalculateCostForServings(null!, 1m));
        Assert.Throws<ArgumentNullException>(() => RecipeCostCalculator.CalculateQuantityNeeded(null!, 1, 1m));
    }
}
