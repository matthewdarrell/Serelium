using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;

namespace BudgetApp.Core.Interfaces;

public interface ICategoryRepository : IRepository<Category>
{
    Task<IEnumerable<Category>> GetActiveCategoriesAsync();
    Task<IEnumerable<Category>> GetCategoriesByTypeAsync(CategoryType type);
    Task<Category?> GetCategoryByNameAsync(string name);
    Task<bool> CategoryNameExistsAsync(string name, int? excludeId = null);
    Task<int> GetUsageCountAsync(int categoryId); // Count of expenses/incomes/transfers/transactions using this category
}
