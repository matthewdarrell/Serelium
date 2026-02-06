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
/// Tests for BudgetPlanService - manages budget plan CRUD and data copying
/// </summary>
public class BudgetPlanServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly BudgetPlanService _planService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public BudgetPlanServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _planService = new BudgetPlanService(_unitOfWork);
        _categoryService = new CategoryService(_unitOfWork);
        _accountService = new AccountService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<Category> CreateCategoryAsync(string name = "Test Category", CategoryType type = CategoryType.Fixed)
    {
        var category = new Category
        {
            Name = name,
            Type = type,
            Color = "#000000",
            IsActive = true
        };
        return await _categoryService.CreateCategoryAsync(category);
    }

    private async Task<CheckingAccount> CreateCheckingAccountAsync(string name = "Checking", decimal balance = 5000m)
    {
        var account = new CheckingAccount { Name = name, Balance = balance };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<CreditCardAccount> CreateCreditCardAccountAsync(string name = "Credit Card", decimal currentBalance = 500m)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            Balance = -currentBalance,
            CreditLimit = 5000m,
            CurrentBalance = currentBalance,
            PaymentDate = 15,
            StatementDay = 1
        };
        return (CreditCardAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task CreateExpenseAsync(int categoryId, int? accountId, string name = "Expense", decimal amount = 100m)
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = accountId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task CreateIncomeAsync(int categoryId, int? accountId, string name = "Income", decimal amount = 5000m)
    {
        var income = new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = accountId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            IsActive = true
        };
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task CreateTransferAsync(int categoryId, int? fromId, int? toId, string name = "Transfer", decimal amount = 500m)
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
    }

    #endregion

    #region CreatePlanAsync

    [Fact]
    public async Task UserCreatesPlan_WithValidName_ShouldSucceed()
    {
        // Act
        var plan = await _planService.CreatePlanAsync("Test Plan", "A test plan");

        // Assert
        Assert.True(plan.Id > 0);
        Assert.Equal("Test Plan", plan.Name);
        Assert.Equal("A test plan", plan.Description);
        Assert.True(plan.IsActive);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldCopyRealBudgetData()
    {
        // Arrange - Set up real budget with data
        var category = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        var account = await CreateCheckingAccountAsync("Main Checking", 5000m);
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 1500m);
        await CreateIncomeAsync(category.Id, account.Id, "Salary", 5000m);

        // Act
        var plan = await _planService.CreatePlanAsync("My Plan");

        // Assert - Plan data should be copies of real budget
        // Use FindUnfilteredAsync to bypass global query filter (which scopes to current plan context)
        var planCategories = (await _unitOfWork.Categories.FindUnfilteredAsync(c => c.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(planCategories);
        Assert.Equal("Housing", planCategories[0].Name);

        var planAccounts = (await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(planAccounts);
        Assert.Equal("Main Checking", planAccounts[0].Name);
        Assert.Equal(5000m, planAccounts[0].Balance);

        var planExpenses = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(planExpenses);
        Assert.Equal("Rent", planExpenses[0].Name);
        Assert.Equal(1500m, planExpenses[0].Amount);

        var planIncomes = (await _unitOfWork.Incomes.FindUnfilteredAsync(i => i.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(planIncomes);
        Assert.Equal("Salary", planIncomes[0].Name);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldRemapForeignKeys()
    {
        // Arrange
        var category = await CreateCategoryAsync("Housing");
        var account = await CreateCheckingAccountAsync("Main Checking");
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 1500m);

        // Act
        var plan = await _planService.CreatePlanAsync("FK Test Plan");

        // Assert - Plan expense should reference plan's category and account, not the real ones
        var planExpenses = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.BudgetPlanId == plan.Id)).ToList();
        var planCategories = (await _unitOfWork.Categories.FindUnfilteredAsync(c => c.BudgetPlanId == plan.Id)).ToList();
        var planAccounts = (await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == plan.Id)).ToList();

        Assert.Single(planExpenses);
        // The expense's CategoryId should match the plan's category, not the real one
        Assert.Contains(planCategories, c => c.Id == planExpenses[0].CategoryId);
        // The expense's PaymentAccountId should match the plan's account, not the real one
        Assert.Contains(planAccounts, a => a.Id == planExpenses[0].PaymentAccountId);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldCopyCreditCardAccounts()
    {
        // Arrange
        var creditCard = await CreateCreditCardAccountAsync("Chase Visa", 1500m);

        // Act
        var plan = await _planService.CreatePlanAsync("CC Plan");

        // Assert
        var planAccounts = (await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(planAccounts);
        var planCC = planAccounts[0] as CreditCardAccount;
        Assert.NotNull(planCC);
        Assert.Equal("Chase Visa", planCC.Name);
        Assert.Equal(5000m, planCC.CreditLimit);
        Assert.Equal(1500m, planCC.CurrentBalance);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldCopyTransfersWithRemappedAccounts()
    {
        // Arrange
        var category = await CreateCategoryAsync("Savings", CategoryType.Savings);
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);
        await CreateTransferAsync(category.Id, checking.Id, savings.Id, "Monthly Savings", 500m);

        // Act
        var plan = await _planService.CreatePlanAsync("Transfer Plan");

        // Assert
        var planTransfers = (await _unitOfWork.Transfers.FindUnfilteredAsync(t => t.BudgetPlanId == plan.Id)).ToList();
        var planAccounts = (await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == plan.Id)).ToList();

        Assert.Single(planTransfers);
        Assert.Equal("Monthly Savings", planTransfers[0].Name);
        Assert.Equal(500m, planTransfers[0].Amount);
        // Transfer FKs should reference plan accounts
        Assert.Contains(planAccounts, a => a.Id == planTransfers[0].FromAccountId);
        Assert.Contains(planAccounts, a => a.Id == planTransfers[0].ToAccountId);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldRemapRecurringItemExceptionItemId()
    {
        // Arrange - Create real budget with expense and a skip exception
        var category = await CreateCategoryAsync("Housing");
        var account = await CreateCheckingAccountAsync("Checking", 5000m);
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 1500m);

        var realExpenses = (await _unitOfWork.Expenses.FindAsync(e => e.BudgetPlanId == null)).ToList();
        var realExpense = realExpenses[0];

        // Create a recurring item exception that skips the expense on a specific date
        var skipException = new RecurringItemException
        {
            ItemType = "Expense",
            ItemId = realExpense.Id,
            SkipDate = DateTime.UtcNow.Date.AddDays(30),
            Reason = "On vacation",
            IsActive = true
        };
        await _unitOfWork.RecurringItemExceptions.AddAsync(skipException);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var plan = await _planService.CreatePlanAsync("Exception Test Plan");

        // Assert - Exception's ItemId should be remapped to the plan's expense ID
        var planExceptions = (await _unitOfWork.RecurringItemExceptions.FindUnfilteredAsync(
            r => r.BudgetPlanId == plan.Id)).ToList();
        var planExpenses = (await _unitOfWork.Expenses.FindUnfilteredAsync(
            e => e.BudgetPlanId == plan.Id)).ToList();

        Assert.Single(planExceptions);
        Assert.Single(planExpenses);
        Assert.Equal("Expense", planExceptions[0].ItemType);
        Assert.Equal(planExpenses[0].Id, planExceptions[0].ItemId); // Should reference the plan's expense, not the real one
        Assert.NotEqual(realExpense.Id, planExceptions[0].ItemId); // Should NOT reference the real expense
        Assert.Equal("On vacation", planExceptions[0].Reason);
    }

    [Fact]
    public async Task UserCreatesPlan_WithDuplicateName_ShouldThrow()
    {
        // Arrange
        await _planService.CreatePlanAsync("My Plan");

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.CreatePlanAsync("My Plan"));
        Assert.Contains("already exists", exception.Message);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldNotModifyRealBudget()
    {
        // Arrange
        var category = await CreateCategoryAsync("Housing");
        var account = await CreateCheckingAccountAsync("Checking", 5000m);
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 1500m);

        var realCategoriesBefore = (await _unitOfWork.Categories.FindAsync(c => c.BudgetPlanId == null)).Count();
        var realAccountsBefore = (await _unitOfWork.Accounts.FindAsync(a => a.BudgetPlanId == null)).Count();
        var realExpensesBefore = (await _unitOfWork.Expenses.FindAsync(e => e.BudgetPlanId == null)).Count();

        // Act
        await _planService.CreatePlanAsync("No Side Effects");

        // Assert - Real budget should be unchanged
        var realCategoriesAfter = (await _unitOfWork.Categories.FindAsync(c => c.BudgetPlanId == null)).Count();
        var realAccountsAfter = (await _unitOfWork.Accounts.FindAsync(a => a.BudgetPlanId == null)).Count();
        var realExpensesAfter = (await _unitOfWork.Expenses.FindAsync(e => e.BudgetPlanId == null)).Count();

        Assert.Equal(realCategoriesBefore, realCategoriesAfter);
        Assert.Equal(realAccountsBefore, realAccountsAfter);
        Assert.Equal(realExpensesBefore, realExpensesAfter);
    }

    #endregion

    #region GetAllPlansAsync

    [Fact]
    public async Task UserViewsAllPlans_ShouldReturnActivePlans()
    {
        // Arrange
        await _planService.CreatePlanAsync("Plan A");
        await _planService.CreatePlanAsync("Plan B");

        // Act
        var plans = (await _planService.GetAllPlansAsync()).ToList();

        // Assert
        Assert.Equal(2, plans.Count);
        Assert.Contains(plans, p => p.Name == "Plan A");
        Assert.Contains(plans, p => p.Name == "Plan B");
    }

    [Fact]
    public async Task UserViewsAllPlans_WithNoPlans_ShouldReturnEmpty()
    {
        // Act
        var plans = await _planService.GetAllPlansAsync();

        // Assert
        Assert.Empty(plans);
    }

    #endregion

    #region GetPlanAsync

    [Fact]
    public async Task UserGetsPlan_WithValidId_ShouldReturnPlan()
    {
        // Arrange
        var created = await _planService.CreatePlanAsync("Test Plan", "Description");

        // Act
        var plan = await _planService.GetPlanAsync(created.Id);

        // Assert
        Assert.NotNull(plan);
        Assert.Equal("Test Plan", plan.Name);
        Assert.Equal("Description", plan.Description);
    }

    [Fact]
    public async Task UserGetsPlan_WithInvalidId_ShouldReturnNull()
    {
        // Act
        var plan = await _planService.GetPlanAsync(99999);

        // Assert
        Assert.Null(plan);
    }

    #endregion

    #region DeletePlanAsync

    [Fact]
    public async Task UserDeletesPlan_ShouldRemovePlan()
    {
        // Arrange
        var plan = await _planService.CreatePlanAsync("To Delete");

        // Act
        await _planService.DeletePlanAsync(plan.Id);

        // Assert
        var result = await _planService.GetPlanAsync(plan.Id);
        Assert.Null(result);
    }

    [Fact]
    public async Task UserDeletesPlan_WithInvalidId_ShouldThrow()
    {
        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.DeletePlanAsync(99999));
    }

    #endregion

    #region RenamePlanAsync

    [Fact]
    public async Task UserRenamesPlan_WithValidName_ShouldSucceed()
    {
        // Arrange
        var plan = await _planService.CreatePlanAsync("Original Name");

        // Act
        var renamed = await _planService.RenamePlanAsync(plan.Id, "New Name");

        // Assert
        Assert.Equal("New Name", renamed.Name);
        Assert.NotNull(renamed.UpdatedDate);
    }

    [Fact]
    public async Task UserRenamesPlan_WithDuplicateName_ShouldThrow()
    {
        // Arrange
        await _planService.CreatePlanAsync("Plan A");
        var planB = await _planService.CreatePlanAsync("Plan B");

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.RenamePlanAsync(planB.Id, "Plan A"));
        Assert.Contains("already exists", exception.Message);
    }

    [Fact]
    public async Task UserRenamesPlan_WithSameName_ShouldSucceed()
    {
        // Arrange
        var plan = await _planService.CreatePlanAsync("Same Name");

        // Act - Renaming to same name should be allowed
        var renamed = await _planService.RenamePlanAsync(plan.Id, "Same Name");

        // Assert
        Assert.Equal("Same Name", renamed.Name);
    }

    [Fact]
    public async Task UserRenamesPlan_WithInvalidId_ShouldThrow()
    {
        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.RenamePlanAsync(99999, "New Name"));
    }

    #endregion

    #region ApplyPlanAsync

    [Fact]
    public async Task UserAppliesPlan_ShouldArchiveRealBudget()
    {
        // Arrange - Create real budget data
        var category = await CreateCategoryAsync("Housing");
        var account = await CreateCheckingAccountAsync("Checking", 5000m);
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 1500m);

        // Create a plan
        var plan = await _planService.CreatePlanAsync("Apply Me");

        // Act
        await _planService.ApplyPlanAsync(plan.Id);

        // Assert - An archive plan should exist
        var allPlans = (await _planService.GetAllPlansAsync()).ToList();
        Assert.Single(allPlans);
        Assert.StartsWith("Archive ", allPlans[0].Name);
    }

    [Fact]
    public async Task UserAppliesPlan_PlanDataShouldBecomeRealBudget()
    {
        // Arrange - Create real budget with one category
        var realCategory = await CreateCategoryAsync("Old Category");
        var realAccount = await CreateCheckingAccountAsync("Old Account", 1000m);

        // Create a plan (copies real data)
        var plan = await _planService.CreatePlanAsync("Apply Me");

        // Verify plan data was copied (uses unfiltered to bypass query filter)
        var planCategories = (await _unitOfWork.Categories.FindUnfilteredAsync(c => c.BudgetPlanId == plan.Id)).ToList();
        var planAccounts = (await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(planCategories);
        Assert.Single(planAccounts);

        // Act - Apply the plan
        await _planService.ApplyPlanAsync(plan.Id);

        // Assert - Plan data should now be the real budget (BudgetPlanId = null)
        var realCategories = (await _unitOfWork.Categories.FindAsync(c => c.BudgetPlanId == null)).ToList();
        var realAccounts = (await _unitOfWork.Accounts.FindAsync(a => a.BudgetPlanId == null)).ToList();

        // The plan's copies should now be the real budget
        Assert.Single(realCategories);
        Assert.Single(realAccounts);
    }

    [Fact]
    public async Task UserAppliesPlan_AppliedPlanShouldBeDeleted()
    {
        // Arrange
        var plan = await _planService.CreatePlanAsync("Apply And Delete");

        // Act
        await _planService.ApplyPlanAsync(plan.Id);

        // Assert - The applied plan should no longer exist
        var result = await _planService.GetPlanAsync(plan.Id);
        Assert.Null(result);
    }

    [Fact]
    public async Task UserAppliesPlan_WithInvalidId_ShouldThrow()
    {
        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.ApplyPlanAsync(99999));
    }

    #endregion
}
