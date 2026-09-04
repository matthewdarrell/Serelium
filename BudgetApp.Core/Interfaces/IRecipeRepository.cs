using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IRecipeRepository : IRepository<Recipe>
{
    Task<IEnumerable<Recipe>> GetActiveRecipesAsync();

    /// <summary>Recipes with their ingredient lines and each line's PantryItem eagerly loaded.</summary>
    Task<IEnumerable<Recipe>> GetRecipesWithIngredientsAsync();

    /// <summary>A single recipe with ingredient lines and PantryItems eagerly loaded.</summary>
    Task<Recipe?> GetRecipeWithIngredientsAsync(int id);

    Task<bool> RecipeNameExistsAsync(string name, int? excludeId = null);
}
