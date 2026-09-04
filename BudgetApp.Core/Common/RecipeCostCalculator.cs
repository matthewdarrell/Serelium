using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Single source of truth for what a recipe costs, derived from its ingredient lines and each
/// linked pantry item's unit price.
///
/// Pure and synchronous. Callers must pass a recipe whose Ingredients (and each line's PantryItem)
/// are already hydrated — see IRecipeRepository.GetRecipeWithIngredientsAsync. Lines with a missing
/// PantryItem contribute zero rather than throwing, so a partially-loaded graph degrades to an
/// understated cost instead of a crash.
/// </summary>
public static class RecipeCostCalculator
{
    /// <summary>
    /// Cost of making the recipe once at its as-entered serving count.
    /// Optional ("to taste") and inactive lines are excluded — the same exclusion the grocery
    /// list applies, so the displayed cost matches what a shopping trip would actually buy.
    /// </summary>
    public static decimal CalculateTotalCost(Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);

        return recipe.Ingredients
            .Where(i => i.IsActive && !i.IsOptional && i.PantryItem != null)
            .Sum(i => i.Quantity * i.PantryItem.UnitPrice);
    }

    /// <summary>
    /// Cost of a single serving. Returns zero when EnteredForServings is non-positive rather than
    /// dividing by zero; the service layer rejects such recipes on write, so this is belt-and-braces
    /// for rows that predate validation.
    /// </summary>
    public static decimal CalculateCostPerServing(Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);

        if (recipe.EnteredForServings <= 0)
            return 0m;

        return CalculateTotalCost(recipe) / recipe.EnteredForServings;
    }

    /// <summary>
    /// Cost of making the recipe for <paramref name="servings"/> people, scaling from the
    /// as-entered serving count.
    /// </summary>
    public static decimal CalculateCostForServings(Recipe recipe, decimal servings)
    {
        ArgumentNullException.ThrowIfNull(recipe);

        if (servings <= 0)
            return 0m;

        return CalculateCostPerServing(recipe) * servings;
    }

    /// <summary>
    /// Quantity of a pantry item this recipe needs for <paramref name="servings"/> people,
    /// summing duplicate ingredient lines for the same item ("1 cup for dough + 2 tbsp for dusting").
    /// </summary>
    public static decimal CalculateQuantityNeeded(Recipe recipe, int pantryItemId, decimal servings)
    {
        ArgumentNullException.ThrowIfNull(recipe);

        if (servings <= 0 || recipe.EnteredForServings <= 0)
            return 0m;

        var scale = servings / recipe.EnteredForServings;

        return recipe.Ingredients
            .Where(i => i.IsActive && !i.IsOptional && i.PantryItemId == pantryItemId)
            .Sum(i => i.Quantity * scale);
    }
}
