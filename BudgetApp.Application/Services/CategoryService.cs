using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class CategoryService : ICategoryService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;

    public CategoryService(IUnitOfWork unitOfWork, IPlanContextService planContext)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
    }

    public async Task<IEnumerable<Category>> GetAllCategoriesAsync()
    {
        return await _unitOfWork.Categories.GetAllAsync();
    }

    public async Task<IEnumerable<Category>> GetActiveCategoriesAsync()
    {
        return await _unitOfWork.Categories.GetActiveCategoriesAsync();
    }

    public async Task<IEnumerable<Category>> GetCategoriesByTypeAsync(CategoryType type)
    {
        return await _unitOfWork.Categories.GetCategoriesByTypeAsync(type);
    }

    public async Task<Category?> GetCategoryByIdAsync(int id)
    {
        return await _unitOfWork.Categories.GetByIdAsync(id);
    }

    public async Task<Category?> GetCategoryByNameAsync(string name)
    {
        return await _unitOfWork.Categories.GetCategoryByNameAsync(name);
    }

    public async Task<Category> CreateCategoryAsync(Category category)
    {
        // Validate unique name
        var exists = await _unitOfWork.Categories.CategoryNameExistsAsync(category.Name);
        if (exists)
        {
            throw new InvalidOperationException($"A category with the name '{category.Name}' already exists.");
        }

        // Categories are reference data shared across real budget and all plans. They are never
        // plan-scoped, even when created while a plan is active.
        var newCategory = new Category
        {
            Name = category.Name,
            Type = category.Type,
            Description = category.Description ?? string.Empty,
            Color = CategoryColor.Normalize(category.Color),
            IsActive = true,
            CreatedDate = DateTime.UtcNow,
            BudgetPlanId = null
        };

        var createdCategory = await _unitOfWork.Categories.AddAsync(newCategory);
        await _unitOfWork.SaveChangesAsync();

        return createdCategory;
    }

    public async Task<Category> UpdateCategoryAsync(Category category)
    {
        // Validate unique name (excluding current category)
        var exists = await _unitOfWork.Categories.CategoryNameExistsAsync(category.Name, category.Id);
        if (exists)
        {
            throw new InvalidOperationException($"A category with the name '{category.Name}' already exists.");
        }

        // Fetch the existing tracked entity
        var existingCategory = await _unitOfWork.Categories.GetByIdAsync(category.Id);
        if (existingCategory == null)
        {
            throw new InvalidOperationException($"Category with ID {category.Id} not found.");
        }

        // Update properties
        existingCategory.Name = category.Name;
        existingCategory.Type = category.Type;
        existingCategory.Description = category.Description;
        existingCategory.Color = CategoryColor.Normalize(category.Color);
        existingCategory.IsActive = category.IsActive;
        existingCategory.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Categories.UpdateAsync(existingCategory);
        await _unitOfWork.SaveChangesAsync();

        return existingCategory;
    }

    public async Task DeleteCategoryAsync(int id)
    {
        // Check if category is in use
        var canDelete = await CanDeleteCategoryAsync(id);
        if (!canDelete)
        {
            var usageCount = await GetUsageCountAsync(id);
            throw new InvalidOperationException($"Cannot delete category. It is currently in use by {usageCount} item(s).");
        }

        await _unitOfWork.Categories.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<bool> CanDeleteCategoryAsync(int id)
    {
        var usageCount = await _unitOfWork.Categories.GetUsageCountAsync(id);
        return usageCount == 0;
    }

    public async Task<int> GetUsageCountAsync(int id)
    {
        return await _unitOfWork.Categories.GetUsageCountAsync(id);
    }
}
