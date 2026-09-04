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
/// Tests for IncomeService following user-centric testing philosophy
/// Tests model real-world user behavior and workflows
/// </summary>
public class IncomeServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IncomeService _incomeService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public IncomeServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _incomeService = new IncomeService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
        _categoryService = new CategoryService(_unitOfWork, new PlanContextService());
        _accountService = new AccountService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<Category> CreateCategoryAsync(string name = "Test Category")
    {
        var category = new Category
        {
            Name = name,
            Description = "Test category",
            Type = CategoryType.Fixed,
            Color = "#000000"
        };
        return await _categoryService.CreateCategoryAsync(category);
    }

    private async Task<CheckingAccount> CreateCheckingAccountAsync(string name = "Test Checking", decimal balance = 5000m)
    {
        var account = new CheckingAccount
        {
            Name = name,
            Balance = balance,
            Description = "Test checking account"
        };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<Income> CreateIncomeAsync(
        Category category,
        Account? account = null,
        string name = "Test Income",
        decimal amount = 2000m,
        string frequency = "Monthly")
    {
        var income = new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = category.Id,
            DepositAccountId = account?.Id,
            StartDate = DateTime.Today,
            Frequency = frequency,
            IsActive = true
        };
        return await _incomeService.CreateIncomeAsync(income);
    }

    #endregion

    #region CRUD Operations

    [Fact]
    public async Task UserCreatesIncome_WithValidData_ShouldSucceed()
    {
        // Arrange - User wants to add a new income source
        var category = await CreateCategoryAsync("Salary");
        var income = new Income
        {
            Name = "Primary Job",
            Amount = 5000m,
            CategoryId = category.Id,
            StartDate = DateTime.Today,
            Frequency = "Biweekly"
        };

        // Act - User creates the income
        var created = await _incomeService.CreateIncomeAsync(income);

        // Assert - Income should be created with UTC timestamp
        Assert.True(created.Id > 0);
        Assert.Equal(DateTimeKind.Utc, created.CreatedDate.Kind);
        Assert.True(created.IsActive);
        Assert.Equal("Primary Job", created.Name);
        Assert.Equal(5000m, created.Amount);
    }

    [Fact]
    public async Task UserCreatesIncome_LinkedToAccount_ShouldSetDepositAccountId()
    {
        // Arrange - User wants income deposited to specific account
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Main Checking");
        var income = new Income
        {
            Name = "Salary",
            Amount = 3000m,
            CategoryId = category.Id,
            DepositAccountId = account.Id,
            StartDate = DateTime.Today,
            Frequency = "Biweekly"
        };

        // Act - User creates the income
        var created = await _incomeService.CreateIncomeAsync(income);

        // Assert - Income should be linked to account
        Assert.Equal(account.Id, created.DepositAccountId);
    }

    [Fact]
    public async Task UserViewsAllIncomes_AfterCreatingSeveral_ShouldSeeAll()
    {
        // Arrange - User creates multiple income sources
        var category = await CreateCategoryAsync();
        await CreateIncomeAsync(category, name: "Salary", amount: 5000m);
        await CreateIncomeAsync(category, name: "Freelance", amount: 1000m);
        await CreateIncomeAsync(category, name: "Dividends", amount: 200m);

        // Act - User views all incomes
        var incomes = await _incomeService.GetAllIncomesAsync();

        // Assert - User should see all 3 incomes
        Assert.Equal(3, incomes.Count());
    }

    [Fact]
    public async Task UserGetsIncomeById_ThatExists_ShouldReturnIncome()
    {
        // Arrange - User has a specific income source
        var category = await CreateCategoryAsync();
        var created = await CreateIncomeAsync(category, name: "Side Hustle", amount: 500m);

        // Act - User looks up the income by ID
        var result = await _incomeService.GetIncomeByIdAsync(created.Id);

        // Assert - Should return the income
        Assert.NotNull(result);
        Assert.Equal("Side Hustle", result.Name);
        Assert.Equal(500m, result.Amount);
    }

    [Fact]
    public async Task UserGetsIncomeById_ThatDoesNotExist_ShouldReturnNull()
    {
        // Act - User looks up a non-existent income
        var result = await _incomeService.GetIncomeByIdAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    [Fact]
    public async Task UserUpdatesIncome_ChangingAmount_ShouldPersist()
    {
        // Arrange - User has an existing income
        var category = await CreateCategoryAsync();
        var income = await CreateIncomeAsync(category, name: "Salary", amount: 5000m);

        // Act - User gets a raise
        income.Amount = 5500m;
        income.Name = "Salary (Raise)";
        var updated = await _incomeService.UpdateIncomeAsync(income);

        // Assert - Changes should persist with UpdatedDate
        Assert.Equal(5500m, updated.Amount);
        Assert.Equal("Salary (Raise)", updated.Name);
        Assert.NotNull(updated.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, updated.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserUpdatesIncome_ChangingFrequency_ShouldPersist()
    {
        // Arrange - User has an existing income
        var category = await CreateCategoryAsync();
        var income = await CreateIncomeAsync(category, name: "Freelance", frequency: "Monthly");

        // Act - User changes from monthly to biweekly
        income.Frequency = "Biweekly";
        var updated = await _incomeService.UpdateIncomeAsync(income);

        // Assert - Frequency should be updated
        Assert.Equal("Biweekly", updated.Frequency);
    }

    [Fact]
    public async Task UserUpdatesIncome_ThatDoesNotExist_ShouldThrowException()
    {
        // Arrange - User tries to update a non-existent income
        var fakeIncome = new Income
        {
            Id = 99999,
            Name = "Fake Income",
            Amount = 1000m
        };

        // Act & Assert - Should throw exception
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _incomeService.UpdateIncomeAsync(fakeIncome)
        );
        Assert.Contains("not found", exception.Message);
    }

    [Fact]
    public async Task UserDeletesIncome_ShouldRemove()
    {
        // Arrange - User has an income they want to remove
        var category = await CreateCategoryAsync();
        var income = await CreateIncomeAsync(category);

        // Act - User deletes the income
        await _incomeService.DeleteIncomeAsync(income.Id);

        // Assert - Income should be removed
        var result = await _incomeService.GetIncomeByIdAsync(income.Id);
        Assert.Null(result);
    }

    #endregion

    #region Queries

    [Fact]
    public async Task UserViewsActiveIncomes_ShouldOnlyShowActive()
    {
        // Arrange - User has active and deleted incomes
        var category = await CreateCategoryAsync();
        await CreateIncomeAsync(category, name: "Active Income");
        var toDelete = await CreateIncomeAsync(category, name: "To Be Deleted");
        await _incomeService.DeleteIncomeAsync(toDelete.Id);

        // Act - User views active incomes
        var activeIncomes = await _incomeService.GetActiveIncomesAsync();

        // Assert - Should only show active incomes
        Assert.Single(activeIncomes);
        Assert.Equal("Active Income", activeIncomes.First().Name);
    }

    [Fact]
    public async Task UserViewsUpcomingIncomes_ShouldShowWithinDaysAhead()
    {
        // Arrange - Use yesterday as StartDate so NextDueDate always falls within 31 days
        // (any calendar month is at most 31 days, so today-1+1month <= today+30 always)
        var category = await CreateCategoryAsync();
        await _incomeService.CreateIncomeAsync(new Income
        {
            Name = "Upcoming Paycheck",
            Amount = 2000m,
            CategoryId = category.Id,
            StartDate = DateTime.Today.AddDays(-1),
            Frequency = "Monthly",
            IsActive = true
        });

        // Act - User views upcoming incomes for next 31 days
        var upcoming = await _incomeService.GetUpcomingIncomesAsync(31);

        // Assert - Should include incomes due within 31 days
        Assert.NotEmpty(upcoming);
    }

    [Fact]
    public async Task UserGetsTotalMonthlyIncomes_ShouldCalculateCorrectly()
    {
        // Arrange - User has multiple monthly incomes
        var category = await CreateCategoryAsync();
        await CreateIncomeAsync(category, name: "Salary", amount: 5000m, frequency: "Monthly");
        await CreateIncomeAsync(category, name: "Freelance", amount: 1000m, frequency: "Monthly");
        await CreateIncomeAsync(category, name: "Dividends", amount: 200m, frequency: "Monthly");

        // Act - User views total monthly incomes
        var total = await _incomeService.GetTotalMonthlyIncomesAsync();

        // Assert - Total should be sum of all monthly incomes
        Assert.Equal(6200m, total);
    }

    #endregion

    #region Income With Transactions

    [Fact]
    public async Task UserGetsIncomeWithTransactions_ShouldIncludeTransactionHistory()
    {
        // Arrange - User has an income
        var category = await CreateCategoryAsync();
        var income = await CreateIncomeAsync(category);

        // Act - User views income with transactions
        var incomeWithTransactions = await _incomeService.GetIncomeWithTransactionsAsync(income.Id);

        // Assert - Should return income (empty transactions since we didn't create any)
        Assert.NotNull(incomeWithTransactions);
        Assert.Empty(incomeWithTransactions.Transactions);
    }

    [Fact]
    public async Task UserGetsIncomeWithTransactions_ForNonExistentIncome_ShouldReturnNull()
    {
        // Act - User tries to get non-existent income with transactions
        var result = await _incomeService.GetIncomeWithTransactionsAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    #endregion

    #region Delete All

    [Fact]
    public async Task UserDeletesAllIncomes_ShouldClearAll()
    {
        // Arrange - User has multiple incomes
        var category = await CreateCategoryAsync();
        await CreateIncomeAsync(category, name: "Income 1");
        await CreateIncomeAsync(category, name: "Income 2");
        await CreateIncomeAsync(category, name: "Income 3");

        // Act - User deletes all incomes
        var deletedCount = await _incomeService.DeleteAllIncomesAsync();

        // Assert - All incomes should be deleted
        Assert.Equal(3, deletedCount);
        var remaining = await _incomeService.GetAllIncomesAsync();
        Assert.Empty(remaining);
    }

    #endregion
}
