using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class RecipeService : IRecipeService
{
    private readonly IUnitOfWork _unitOfWork;

    public RecipeService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<Recipe>> GetAllRecipesAsync()
    {
        return await _unitOfWork.Recipes.GetAllAsync();
    }

    public async Task<IEnumerable<Recipe>> GetActiveRecipesAsync()
    {
        return await _unitOfWork.Recipes.GetActiveRecipesAsync();
    }

    public async Task<IEnumerable<Recipe>> GetRecipesWithIngredientsAsync()
    {
        return await _unitOfWork.Recipes.GetRecipesWithIngredientsAsync();
    }

    public async Task<Recipe?> GetRecipeByIdAsync(int id)
    {
        return await _unitOfWork.Recipes.GetByIdAsync(id);
    }

    public async Task<Recipe?> GetRecipeWithIngredientsAsync(int id)
    {
        return await _unitOfWork.Recipes.GetRecipeWithIngredientsAsync(id);
    }

    public async Task<Recipe> CreateRecipeAsync(Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        await ValidateRecipeAsync(recipe, excludeId: null);

        var newRecipe = new Recipe
        {
            Name = recipe.Name.Trim(),
            Description = recipe.Description?.Trim() ?? string.Empty,
            Instructions = recipe.Instructions?.Trim() ?? string.Empty,
            EnteredForServings = recipe.EnteredForServings,
            PrepMinutes = recipe.PrepMinutes,
            CookMinutes = recipe.CookMinutes,
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        };

        var created = await _unitOfWork.Recipes.AddAsync(newRecipe);
        await _unitOfWork.SaveChangesAsync();

        // Ingredient lines supplied on the incoming graph are saved after the recipe exists, so
        // they pick up the database-assigned RecipeId rather than the caller's placeholder.
        if (recipe.Ingredients.Any())
        {
            await ReplaceIngredientsAsync(created.Id, recipe.Ingredients);
        }

        return created;
    }

    public async Task<Recipe> UpdateRecipeAsync(Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        await ValidateRecipeAsync(recipe, excludeId: recipe.Id);

        var existing = await _unitOfWork.Recipes.GetByIdAsync(recipe.Id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Recipe with ID {recipe.Id} not found.");
        }

        existing.Name = recipe.Name.Trim();
        existing.Description = recipe.Description?.Trim() ?? string.Empty;
        existing.Instructions = recipe.Instructions?.Trim() ?? string.Empty;
        existing.EnteredForServings = recipe.EnteredForServings;
        existing.PrepMinutes = recipe.PrepMinutes;
        existing.CookMinutes = recipe.CookMinutes;
        existing.IsActive = recipe.IsActive;
        existing.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Recipes.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
    }

    public async Task DeleteRecipeAsync(int id)
    {
        var existing = await _unitOfWork.Recipes.GetByIdAsync(id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Recipe with ID {id} not found.");
        }

        // Ingredient lines cascade with the recipe (configured in BudgetDbContext), so they are
        // deliberately not deleted by hand here.
        await _unitOfWork.Recipes.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<RecipeIngredient> AddIngredientAsync(RecipeIngredient ingredient)
    {
        ArgumentNullException.ThrowIfNull(ingredient);
        await ValidateIngredientAsync(ingredient);

        var newIngredient = new RecipeIngredient
        {
            RecipeId = ingredient.RecipeId,
            PantryItemId = ingredient.PantryItemId,
            Quantity = ingredient.Quantity,
            IsOptional = ingredient.IsOptional,
            Notes = ingredient.Notes?.Trim() ?? string.Empty,
            SortOrder = ingredient.SortOrder,
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        };

        var created = await _unitOfWork.RecipeIngredients.AddAsync(newIngredient);
        await _unitOfWork.SaveChangesAsync();

        return created;
    }

    public async Task<RecipeIngredient> UpdateIngredientAsync(RecipeIngredient ingredient)
    {
        ArgumentNullException.ThrowIfNull(ingredient);
        await ValidateIngredientAsync(ingredient);

        var existing = await _unitOfWork.RecipeIngredients.GetByIdAsync(ingredient.Id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Recipe ingredient with ID {ingredient.Id} not found.");
        }

        existing.PantryItemId = ingredient.PantryItemId;
        existing.Quantity = ingredient.Quantity;
        existing.IsOptional = ingredient.IsOptional;
        existing.Notes = ingredient.Notes?.Trim() ?? string.Empty;
        existing.SortOrder = ingredient.SortOrder;
        existing.IsActive = ingredient.IsActive;
        existing.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.RecipeIngredients.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
    }

    public async Task RemoveIngredientAsync(int ingredientId)
    {
        var existing = await _unitOfWork.RecipeIngredients.GetByIdAsync(ingredientId);
        if (existing == null)
        {
            throw new InvalidOperationException($"Recipe ingredient with ID {ingredientId} not found.");
        }

        await _unitOfWork.RecipeIngredients.DeleteAsync(ingredientId);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<Recipe> ReplaceIngredientsAsync(int recipeId, IEnumerable<RecipeIngredient> ingredients)
    {
        ArgumentNullException.ThrowIfNull(ingredients);

        var recipe = await _unitOfWork.Recipes.GetRecipeWithIngredientsAsync(recipeId);
        if (recipe == null)
        {
            throw new InvalidOperationException($"Recipe with ID {recipeId} not found.");
        }

        var incoming = ingredients.ToList();

        // Validate every line before touching the database, so a bad line can't leave the recipe
        // with half its ingredients removed.
        foreach (var ingredient in incoming)
        {
            ingredient.RecipeId = recipeId;
            await ValidateIngredientAsync(ingredient);
        }

        foreach (var existing in recipe.Ingredients.ToList())
        {
            await _unitOfWork.RecipeIngredients.DeleteAsync(existing);
        }

        var sortOrder = 0;
        foreach (var ingredient in incoming)
        {
            await _unitOfWork.RecipeIngredients.AddAsync(new RecipeIngredient
            {
                RecipeId = recipeId,
                PantryItemId = ingredient.PantryItemId,
                Quantity = ingredient.Quantity,
                IsOptional = ingredient.IsOptional,
                Notes = ingredient.Notes?.Trim() ?? string.Empty,
                SortOrder = sortOrder++,
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            });
        }

        await _unitOfWork.SaveChangesAsync();

        return (await _unitOfWork.Recipes.GetRecipeWithIngredientsAsync(recipeId))!;
    }

    public async Task<decimal> GetCostPerServingAsync(int recipeId)
    {
        var recipe = await _unitOfWork.Recipes.GetRecipeWithIngredientsAsync(recipeId);
        if (recipe == null)
        {
            throw new InvalidOperationException($"Recipe with ID {recipeId} not found.");
        }

        return RecipeCostCalculator.CalculateCostPerServing(recipe);
    }

    // ---- Validation ----

    private async Task ValidateRecipeAsync(Recipe recipe, int? excludeId)
    {
        if (string.IsNullOrWhiteSpace(recipe.Name))
        {
            throw new InvalidOperationException("Recipe name is required.");
        }

        // EnteredForServings divides every scaled quantity and the per-serving cost.
        if (recipe.EnteredForServings <= 0)
        {
            throw new InvalidOperationException("Recipe servings must be greater than zero.");
        }

        if (recipe.PrepMinutes is < 0 || recipe.CookMinutes is < 0)
        {
            throw new InvalidOperationException("Prep and cook minutes cannot be negative.");
        }

        var nameExists = await _unitOfWork.Recipes.RecipeNameExistsAsync(recipe.Name.Trim(), excludeId);
        if (nameExists)
        {
            throw new InvalidOperationException($"A recipe named '{recipe.Name.Trim()}' already exists.");
        }
    }

    private async Task ValidateIngredientAsync(RecipeIngredient ingredient)
    {
        if (ingredient.Quantity <= 0)
        {
            throw new InvalidOperationException("Ingredient quantity must be greater than zero.");
        }

        var pantryItem = await _unitOfWork.PantryItems.GetByIdAsync(ingredient.PantryItemId);
        if (pantryItem == null)
        {
            throw new InvalidOperationException($"Pantry item with ID {ingredient.PantryItemId} not found.");
        }

        var recipe = await _unitOfWork.Recipes.GetByIdAsync(ingredient.RecipeId);
        if (recipe == null)
        {
            throw new InvalidOperationException($"Recipe with ID {ingredient.RecipeId} not found.");
        }
    }
}
