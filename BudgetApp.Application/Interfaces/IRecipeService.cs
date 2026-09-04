using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IRecipeService
{
    Task<IEnumerable<Recipe>> GetAllRecipesAsync();
    Task<IEnumerable<Recipe>> GetActiveRecipesAsync();

    /// <summary>Recipes with ingredients and pantry items hydrated — required for cost display.</summary>
    Task<IEnumerable<Recipe>> GetRecipesWithIngredientsAsync();

    Task<Recipe?> GetRecipeByIdAsync(int id);
    Task<Recipe?> GetRecipeWithIngredientsAsync(int id);

    Task<Recipe> CreateRecipeAsync(Recipe recipe);
    Task<Recipe> UpdateRecipeAsync(Recipe recipe);
    Task DeleteRecipeAsync(int id);

    // ---- Ingredient lines ----

    Task<RecipeIngredient> AddIngredientAsync(RecipeIngredient ingredient);
    Task<RecipeIngredient> UpdateIngredientAsync(RecipeIngredient ingredient);
    Task RemoveIngredientAsync(int ingredientId);

    /// <summary>
    /// Replaces a recipe's ingredient lines wholesale. The recipe editor edits lines in-memory and
    /// commits them in one go, so this saves the whole set atomically rather than leaving the
    /// recipe half-updated if one line fails validation.
    /// </summary>
    Task<Recipe> ReplaceIngredientsAsync(int recipeId, IEnumerable<RecipeIngredient> ingredients);

    /// <summary>Cost of one serving, using each ingredient's pantry unit price.</summary>
    Task<decimal> GetCostPerServingAsync(int recipeId);
}
