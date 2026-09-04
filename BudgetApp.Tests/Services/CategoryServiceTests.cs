using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for CategoryService following user-centric testing philosophy
/// Tests model real-world user behavior and workflows
/// </summary>
public class CategoryServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CategoryService _categoryService;

    public CategoryServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _categoryService = new CategoryService(_unitOfWork, new PlanContextService());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task UserCreatesCategory_WithValidData_ShouldSucceed()
    {
        // Arrange - User wants to create a category for fixed expenses
        var category = new Category
        {
            Name = "Housing",
            Description = "Rent, mortgage, utilities",
            Color = "#FF5733",
            Type = CategoryType.Fixed
        };

        // Act - User creates the category
        var createdCategory = await _categoryService.CreateCategoryAsync(category);

        // Assert - Category should be created with UTC timestamp
        Assert.True(createdCategory.Id > 0, "Category should have an ID assigned");
        Assert.Equal(DateTimeKind.Utc, createdCategory.CreatedDate.Kind);
        Assert.True(createdCategory.IsActive);
        Assert.Null(createdCategory.UpdatedDate);
        Assert.Equal("Housing", createdCategory.Name);
    }

    [Fact]
    public async Task UserViewsAllCategories_AfterCreatingSeveral_ShouldSeeAllActive()
    {
        // Arrange - User has created multiple categories
        var categories = new List<Category>
        {
            new Category { Name = "Housing", Type = CategoryType.Fixed, Color = "#FF5733" },
            new Category { Name = "Food", Type = CategoryType.Flexible, Color = "#33FF57" },
            new Category { Name = "Emergency Fund", Type = CategoryType.Savings, Color = "#3357FF" },
            new Category { Name = "Retirement", Type = CategoryType.Investing, Color = "#FF33F5" }
        };

        foreach (var cat in categories)
        {
            await _categoryService.CreateCategoryAsync(cat);
        }

        // Act - User views all categories
        var result = await _categoryService.GetActiveCategoriesAsync();

        // Assert - User should see all 4 categories
        Assert.Equal(4, result.Count());
        Assert.All(result, c => Assert.True(c.IsActive));
    }

    [Fact]
    public async Task UserUpdatesCategory_ChangingNameAndColor_ShouldPersist()
    {
        // Arrange - User has an existing category
        var category = new Category
        {
            Name = "Transport",
            Type = CategoryType.Flexible,
            Color = "#000000",
            Description = "Original description"
        };
        var createdCategory = await _categoryService.CreateCategoryAsync(category);

        // Act - User updates the category
        createdCategory.Name = "Transportation";
        createdCategory.Color = "#FFFFFF";
        createdCategory.Description = "Car, gas, public transport";
        var updatedCategory = await _categoryService.UpdateCategoryAsync(createdCategory);

        // Assert - Changes should be persisted with UpdatedDate set
        Assert.NotNull(updatedCategory);
        Assert.Equal("Transportation", updatedCategory.Name);
        Assert.Equal("#FFFFFF", updatedCategory.Color);
        Assert.Equal("Car, gas, public transport", updatedCategory.Description);
        Assert.NotNull(updatedCategory.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, updatedCategory.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserDeletesCategory_ThatIsNotInUse_ShouldRemove()
    {
        // Arrange - User has a category they no longer need
        var category = new Category
        {
            Name = "Temporary",
            Type = CategoryType.Flexible,
            Color = "#123456"
        };
        var createdCategory = await _categoryService.CreateCategoryAsync(category);

        // Act - User deletes the category (hard delete)
        await _categoryService.DeleteCategoryAsync(createdCategory.Id);

        // Assert - Category should be removed from database
        var result = await _categoryService.GetCategoryByIdAsync(createdCategory.Id);
        Assert.Null(result);

        // User should not see it in active categories list
        var activeCategories = await _categoryService.GetActiveCategoriesAsync();
        Assert.DoesNotContain(activeCategories, c => c.Id == createdCategory.Id);
    }

    [Fact]
    public async Task UserFiltersCategories_ByType_ShouldOnlySeeMatchingType()
    {
        // Arrange - User has categories of different types
        await _categoryService.CreateCategoryAsync(new Category { Name = "Groceries", Type = CategoryType.Flexible, Color = "#111111" });
        await _categoryService.CreateCategoryAsync(new Category { Name = "Rent", Type = CategoryType.Fixed, Color = "#222222" });
        await _categoryService.CreateCategoryAsync(new Category { Name = "Emergency Fund", Type = CategoryType.Savings, Color = "#333333" });
        await _categoryService.CreateCategoryAsync(new Category { Name = "Stocks", Type = CategoryType.Investing, Color = "#444444" });

        // Act - User filters to see only fixed categories
        var fixedCategories = await _categoryService.GetCategoriesByTypeAsync(CategoryType.Fixed);

        // Assert - User should see only fixed categories
        Assert.Single(fixedCategories);
        Assert.All(fixedCategories, c => Assert.Equal(CategoryType.Fixed, c.Type));
    }

    [Fact]
    public async Task UserCreatesCategory_WithDuplicateName_ShouldThrowException()
    {
        // Arrange - User has an existing category
        var firstCategory = new Category { Name = "Personal", Type = CategoryType.Fixed, Color = "#111111" };
        await _categoryService.CreateCategoryAsync(firstCategory);

        // Act & Assert - User tries to create duplicate name, should fail
        var duplicateCategory = new Category { Name = "Personal", Type = CategoryType.Flexible, Color = "#222222" };
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _categoryService.CreateCategoryAsync(duplicateCategory)
        );
        Assert.Contains("already exists", exception.Message);
    }

    [Fact]
    public async Task UserSearchesCategories_ByName_ShouldFindMatches()
    {
        // Arrange - User has many categories
        await _categoryService.CreateCategoryAsync(new Category { Name = "Home Insurance", Type = CategoryType.Fixed, Color = "#111111" });
        await _categoryService.CreateCategoryAsync(new Category { Name = "Car Insurance", Type = CategoryType.Fixed, Color = "#222222" });
        await _categoryService.CreateCategoryAsync(new Category { Name = "Healthcare", Type = CategoryType.Fixed, Color = "#333333" });
        await _categoryService.CreateCategoryAsync(new Category { Name = "Groceries", Type = CategoryType.Flexible, Color = "#444444" });

        // Act - User searches for "Insurance"
        var allCategories = await _categoryService.GetActiveCategoriesAsync();
        var insuranceCategories = allCategories.Where(c => c.Name.Contains("Insurance", StringComparison.OrdinalIgnoreCase));

        // Assert - User should find both insurance categories
        Assert.Equal(2, insuranceCategories.Count());
        Assert.All(insuranceCategories, c => Assert.Contains("Insurance", c.Name));
    }

    [Fact]
    public async Task UserGetsCategoryById_ThatExists_ShouldReturnCategory()
    {
        // Arrange - User has a specific category
        var category = new Category
        {
            Name = "Utilities",
            Type = CategoryType.Fixed,
            Color = "#ABCDEF",
            Description = "Electric, water, gas"
        };
        var createdCategory = await _categoryService.CreateCategoryAsync(category);

        // Act - User looks up the category by ID
        var result = await _categoryService.GetCategoryByIdAsync(createdCategory.Id);

        // Assert - User should get the full category details
        Assert.NotNull(result);
        Assert.Equal(createdCategory.Id, result.Id);
        Assert.Equal("Utilities", result.Name);
        Assert.Equal("#ABCDEF", result.Color);
        Assert.Equal("Electric, water, gas", result.Description);
    }

    [Fact]
    public async Task UserGetsCategoryById_ThatDoesNotExist_ShouldReturnNull()
    {
        // Arrange - User tries to access a non-existent category
        var nonExistentId = 99999;

        // Act - User looks up the category by ID
        var result = await _categoryService.GetCategoryByIdAsync(nonExistentId);

        // Assert - User should get null
        Assert.Null(result);
    }

    [Fact]
    public async Task UserChecksCategoryUsage_BeforeDeleting_ShouldGetCount()
    {
        // Arrange - User has a category
        var category = new Category
        {
            Name = "Dining Out",
            Type = CategoryType.Flexible,
            Color = "#AABBCC"
        };
        var createdCategory = await _categoryService.CreateCategoryAsync(category);

        // Act - User checks if category is being used
        var usageCount = await _categoryService.GetUsageCountAsync(createdCategory.Id);
        var canDelete = await _categoryService.CanDeleteCategoryAsync(createdCategory.Id);

        // Assert - Category is not in use yet
        Assert.Equal(0, usageCount);
        Assert.True(canDelete);
    }

    [Fact]
    public async Task UserGetsCategoryByName_ThatExists_ShouldReturnCategory()
    {
        // Arrange - User has a category
        var category = new Category
        {
            Name = "Entertainment",
            Type = CategoryType.Flexible,
            Color = "#123ABC"
        };
        var createdCategory = await _categoryService.CreateCategoryAsync(category);

        // Act - User searches by name
        var result = await _categoryService.GetCategoryByNameAsync("Entertainment");

        // Assert - Should find the category
        Assert.NotNull(result);
        Assert.Equal(createdCategory.Id, result.Id);
        Assert.Equal("Entertainment", result.Name);
    }

    [Fact]
    public async Task UserGetsCategoryByName_ThatDoesNotExist_ShouldReturnNull()
    {
        // Arrange - User searches for non-existent category
        // Act
        var result = await _categoryService.GetCategoryByNameAsync("NonExistent");

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task UserUpdatesCategory_WithDuplicateName_ShouldThrowException()
    {
        // Arrange - User has two categories
        var category1 = await _categoryService.CreateCategoryAsync(new Category { Name = "Category1", Type = CategoryType.Fixed, Color = "#111111" });
        var category2 = await _categoryService.CreateCategoryAsync(new Category { Name = "Category2", Type = CategoryType.Fixed, Color = "#222222" });

        // Act & Assert - User tries to rename category2 to category1's name
        category2.Name = "Category1";
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _categoryService.UpdateCategoryAsync(category2)
        );
        Assert.Contains("already exists", exception.Message);
    }
}
