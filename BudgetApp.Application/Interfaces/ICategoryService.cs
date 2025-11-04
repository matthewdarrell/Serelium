using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;

namespace BudgetApp.Application.Interfaces;

public interface ICategoryService
{
    Task<IEnumerable<Category>> GetAllCategoriesAsync();
    Task<IEnumerable<Category>> GetActiveCategoriesAsync();
    Task<IEnumerable<Category>> GetCategoriesByTypeAsync(CategoryType type);
    Task<Category?> GetCategoryByIdAsync(int id);
    Task<Category?> GetCategoryByNameAsync(string name);
    Task<Category> CreateCategoryAsync(Category category);
    Task<Category> UpdateCategoryAsync(Category category);
    Task DeleteCategoryAsync(int id);
    Task<bool> CanDeleteCategoryAsync(int id); // Check if category is in use
    Task<int> GetUsageCountAsync(int id); // Count of items using this category
}
