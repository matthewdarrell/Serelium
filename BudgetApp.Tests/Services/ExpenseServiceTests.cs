using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for ExpenseService following user-centric testing philosophy
/// Tests model real-world user behavior and workflows
/// </summary>
public class ExpenseServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ExpenseService _expenseService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public ExpenseServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _expenseService = new ExpenseService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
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

    private async Task<Expense> CreateExpenseAsync(
        Category category,
        Account? account = null,
        string name = "Test Expense",
        decimal amount = 100m,
        string frequency = "Monthly")
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = category.Id,
            PaymentAccountId = account?.Id,
            StartDate = DateTime.Today,
            Frequency = frequency,
            ExpenseType = "Fixed",
            IsActive = true
        };
        return await _expenseService.CreateExpenseAsync(expense);
    }

    #endregion

    #region CRUD Operations

    [Fact]
    public async Task UserCreatesExpense_WithValidData_ShouldSucceed()
    {
        // Arrange - User wants to add a new expense
        var category = await CreateCategoryAsync("Housing");
        var expense = new Expense
        {
            Name = "Rent",
            Amount = 1500m,
            CategoryId = category.Id,
            StartDate = DateTime.Today,
            Frequency = "Monthly",
            ExpenseType = "Fixed"
        };

        // Act - User creates the expense
        var created = await _expenseService.CreateExpenseAsync(expense);

        // Assert - Expense should be created with UTC timestamp
        Assert.True(created.Id > 0);
        Assert.Equal(DateTimeKind.Utc, created.CreatedDate.Kind);
        Assert.True(created.IsActive);
        Assert.Equal("Rent", created.Name);
        Assert.Equal(1500m, created.Amount);
    }

    [Fact]
    public async Task UserCreatesExpense_LinkedToAccount_ShouldSetPaymentAccountId()
    {
        // Arrange - User wants expense linked to payment account
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        var expense = new Expense
        {
            Name = "Electric Bill",
            Amount = 150m,
            CategoryId = category.Id,
            PaymentAccountId = account.Id,
            StartDate = DateTime.Today,
            Frequency = "Monthly"
        };

        // Act - User creates the expense
        var created = await _expenseService.CreateExpenseAsync(expense);

        // Assert - Expense should be linked to account
        Assert.Equal(account.Id, created.PaymentAccountId);
    }

    [Fact]
    public async Task UserViewsAllExpenses_AfterCreatingSeveral_ShouldSeeAll()
    {
        // Arrange - User creates multiple expenses
        var category = await CreateCategoryAsync();
        await CreateExpenseAsync(category, name: "Rent", amount: 1500m);
        await CreateExpenseAsync(category, name: "Electric", amount: 150m);
        await CreateExpenseAsync(category, name: "Internet", amount: 80m);

        // Act - User views all expenses
        var expenses = await _expenseService.GetAllExpensesAsync();

        // Assert - User should see all 3 expenses
        Assert.Equal(3, expenses.Count());
    }

    [Fact]
    public async Task UserGetsExpenseById_ThatExists_ShouldReturnExpense()
    {
        // Arrange - User has a specific expense
        var category = await CreateCategoryAsync();
        var created = await CreateExpenseAsync(category, name: "Car Insurance", amount: 120m);

        // Act - User looks up the expense by ID
        var result = await _expenseService.GetExpenseByIdAsync(created.Id);

        // Assert - Should return the expense
        Assert.NotNull(result);
        Assert.Equal("Car Insurance", result.Name);
        Assert.Equal(120m, result.Amount);
    }

    [Fact]
    public async Task UserGetsExpenseById_ThatDoesNotExist_ShouldReturnNull()
    {
        // Act - User looks up a non-existent expense
        var result = await _expenseService.GetExpenseByIdAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    [Fact]
    public async Task UserUpdatesExpense_ChangingAmount_ShouldPersist()
    {
        // Arrange - User has an existing expense
        var category = await CreateCategoryAsync();
        var expense = await CreateExpenseAsync(category, name: "Rent", amount: 1500m);

        // Act - User updates the expense (rent increased)
        expense.Amount = 1600m;
        expense.Name = "Rent (Updated)";
        var updated = await _expenseService.UpdateExpenseAsync(expense);

        // Assert - Changes should persist with UpdatedDate
        Assert.Equal(1600m, updated.Amount);
        Assert.Equal("Rent (Updated)", updated.Name);
        Assert.NotNull(updated.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, updated.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserUpdatesExpense_CopyThatCarriesMatchFields_ShouldKeepThem()
    {
        // Arrange - a stored expense already has a policy and an alias
        var category = await CreateCategoryAsync();
        var created = await CreateExpenseAsync(category, name: "Rent", amount: 1500m);
        created.AmountPolicy = AmountPolicies.Fixed;
        created.MatchAlias = "BILT CARD HOUSING";
        await _expenseService.UpdateExpenseAsync(created);

        // Act - the same shape as the expenses page: a fresh copy that carries both fields
        var copy = new Expense
        {
            Id = created.Id,
            Name = created.Name,
            Description = created.Description,
            CategoryId = created.CategoryId,
            Amount = 1600m,
            StartDate = created.StartDate,
            EndDate = created.EndDate,
            Frequency = created.Frequency,
            FrequencyInterval = created.FrequencyInterval,
            ExpenseType = created.ExpenseType,
            PaymentAccountId = created.PaymentAccountId,
            AutoPay = created.AutoPay,
            IsActive = created.IsActive,
            AmountPolicy = created.AmountPolicy,
            MatchAlias = created.MatchAlias
        };
        var updated = await _expenseService.UpdateExpenseAsync(copy);

        // Assert - amount changes; policy and alias stay on the real row
        Assert.Equal(1600m, updated.Amount);
        Assert.Equal(AmountPolicies.Fixed, updated.AmountPolicy);
        Assert.Equal("BILT CARD HOUSING", updated.MatchAlias);

        var reloaded = await _expenseService.GetExpenseByIdAsync(created.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(AmountPolicies.Fixed, reloaded.AmountPolicy);
        Assert.Equal("BILT CARD HOUSING", reloaded.MatchAlias);
    }

    [Fact]
    public async Task UserUpdatesExpense_ThatDoesNotExist_ShouldThrowException()
    {
        // Arrange - User tries to update a non-existent expense
        var fakeExpense = new Expense
        {
            Id = 99999,
            Name = "Fake Expense",
            Amount = 100m
        };

        // Act & Assert - Should throw exception
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _expenseService.UpdateExpenseAsync(fakeExpense)
        );
        Assert.Contains("not found", exception.Message);
    }

    [Fact]
    public async Task UserDeletesExpense_ShouldRemove()
    {
        // Arrange - User has an expense they want to remove
        var category = await CreateCategoryAsync();
        var expense = await CreateExpenseAsync(category);

        // Act - User deletes the expense
        await _expenseService.DeleteExpenseAsync(expense.Id);

        // Assert - Expense should be removed
        var result = await _expenseService.GetExpenseByIdAsync(expense.Id);
        Assert.Null(result);
    }

    #endregion

    #region Queries

    [Fact]
    public async Task UserViewsActiveExpenses_ShouldOnlyShowActive()
    {
        // Arrange - User has active and inactive expenses
        var category = await CreateCategoryAsync();
        var active = await CreateExpenseAsync(category, name: "Active Expense");
        var toDelete = await CreateExpenseAsync(category, name: "To Be Deleted");
        await _expenseService.DeleteExpenseAsync(toDelete.Id);

        // Act - User views active expenses
        var activeExpenses = await _expenseService.GetActiveExpensesAsync();

        // Assert - Should only show active expenses
        Assert.Single(activeExpenses);
        Assert.Equal("Active Expense", activeExpenses.First().Name);
    }

    [Fact]
    public async Task UserViewsUpcomingExpenses_ShouldShowWithinDaysAhead()
    {
        // Arrange - User has expenses with different due dates
        // Use yesterday as StartDate so NextDueDate (~1 month ago + 1 month) always falls within 31 days
        // (any calendar month is at most 31 days, so today-1+1month <= today+30 always)
        var category = await CreateCategoryAsync();
        await _expenseService.CreateExpenseAsync(new Expense
        {
            Name = "Upcoming",
            Amount = 100m,
            CategoryId = category.Id,
            StartDate = DateTime.Today.AddDays(-1),
            Frequency = "Monthly",
            IsActive = true
        });

        // Act - User views upcoming expenses for next 31 days
        var upcoming = await _expenseService.GetUpcomingExpensesAsync(31);

        // Assert - Should include expenses due within 31 days
        Assert.NotEmpty(upcoming);
    }

    [Fact]
    public async Task UserViewsRecurringExpenses_ShouldOnlyShowRecurring()
    {
        // Arrange - User has recurring and one-time expenses
        var category = await CreateCategoryAsync();
        await CreateExpenseAsync(category, name: "Monthly Bill", frequency: "Monthly");
        await CreateExpenseAsync(category, name: "One-Time", frequency: "");

        // Act - User views recurring expenses
        var recurring = await _expenseService.GetRecurringExpensesAsync();

        // Assert - Should only show recurring expenses
        Assert.Single(recurring);
        Assert.Equal("Monthly Bill", recurring.First().Name);
    }

    [Fact]
    public async Task UserGetsTotalMonthlyExpenses_ShouldCalculateCorrectly()
    {
        // Arrange - User has multiple monthly expenses
        var category = await CreateCategoryAsync();
        await CreateExpenseAsync(category, name: "Rent", amount: 1500m, frequency: "Monthly");
        await CreateExpenseAsync(category, name: "Electric", amount: 150m, frequency: "Monthly");
        await CreateExpenseAsync(category, name: "Internet", amount: 80m, frequency: "Monthly");

        // Act - User views total monthly expenses
        var total = await _expenseService.GetTotalMonthlyExpensesAsync();

        // Assert - Total should be sum of all monthly expenses
        Assert.Equal(1730m, total);
    }

    #endregion

    #region Expense With Transactions

    [Fact]
    public async Task UserGetsExpenseWithTransactions_ShouldIncludeTransactionHistory()
    {
        // Arrange - User has an expense
        var category = await CreateCategoryAsync();
        var expense = await CreateExpenseAsync(category);

        // Act - User views expense with transactions
        var expenseWithTransactions = await _expenseService.GetExpenseWithTransactionsAsync(expense.Id);

        // Assert - Should return expense (empty transactions since we didn't create any)
        Assert.NotNull(expenseWithTransactions);
        Assert.Empty(expenseWithTransactions.Transactions);
    }

    [Fact]
    public async Task UserGetsExpenseWithTransactions_ForNonExistentExpense_ShouldReturnNull()
    {
        // Act - User tries to get non-existent expense with transactions
        var result = await _expenseService.GetExpenseWithTransactionsAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    #endregion

    #region Pay Expense (Skipped - InMemory transaction issues)

    [Fact(Skip = "InMemory provider has issues with BeginTransactionAsync - test passes with real database")]
    public async Task UserPaysExpense_WithCheckingAccount_ShouldDeductBalance()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);
        var expense = await CreateExpenseAsync(category, account, "Rent", 1500m);

        // Act
        var result = await _expenseService.PayExpenseAsync(expense.Id, account.Id);

        // Assert
        Assert.True(result);
        var updatedAccount = await _accountService.GetAccountByIdAsync(account.Id);
        Assert.Equal(3500m, updatedAccount?.Balance);
    }

    #endregion

    #region Delete All

    [Fact]
    public async Task UserDeletesAllExpenses_ShouldClearAll()
    {
        // Arrange - User has multiple expenses
        var category = await CreateCategoryAsync();
        await CreateExpenseAsync(category, name: "Expense 1");
        await CreateExpenseAsync(category, name: "Expense 2");
        await CreateExpenseAsync(category, name: "Expense 3");

        // Act - User deletes all expenses
        var deletedCount = await _expenseService.DeleteAllExpensesAsync();

        // Assert - All expenses should be deleted
        Assert.Equal(3, deletedCount);
        var remaining = await _expenseService.GetAllExpensesAsync();
        Assert.Empty(remaining);
    }

    #endregion

    #region Bulk Import

    [Fact]
    public async Task UserBulkImportsExpenses_WithValidData_ShouldCreateAll()
    {
        // Arrange - User has tab-separated expense data (with 15+ columns)
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Main Checking");

        // Header + 2 data rows with all required columns
        var data = "Name\tDescription\tCategory\tAmount\tDue Date\tFrequency\tFirst Due\tNext Due\tBalance\tPayoff Date\tInterest\tType\tPayment Method\tAutoPay\tNotes\n" +
                   "Rent\tMonthly rent\tHousing\t$1,500\t1\tMonthly\t\t\t\t\t\tFixed\tMain Checking\tTRUE\t\n" +
                   "Electric\tElectric bill\tUtilities\t$150\t15\tMonthly\t\t\t\t\t\tVariable\tMain Checking\tFALSE\t";

        // Act - User imports the data
        var imported = await _expenseService.BulkImportExpensesAsync(data);

        // Assert - Expenses should be created
        Assert.Equal(2, imported.Count);
        Assert.Contains(imported, e => e.Name == "Rent");
        Assert.Contains(imported, e => e.Name == "Electric");
    }

    [Fact]
    public async Task UserBulkImportsExpenses_WithInvalidRow_ShouldSkipAndContinue()
    {
        // Arrange - Data with one invalid row (too few columns)
        var category = await CreateCategoryAsync();
        var data = "Name\tDescription\tCategory\tAmount\tDue Date\tFrequency\tFirst Due\tNext Due\tBalance\tPayoff Date\tInterest\tType\tPayment Method\tAutoPay\tNotes\n" +
                   "Rent\tMonthly rent\tHousing\t$1,500\t1\tMonthly\t\t\t\t\t\tFixed\tMain Checking\tTRUE\t\n" +
                   "Invalid\tToo few columns\n" +
                   "Electric\tElectric bill\tUtilities\t$150\t15\tMonthly\t\t\t\t\t\tVariable\t\tFALSE\t";

        // Act - User imports the data
        var imported = await _expenseService.BulkImportExpensesAsync(data);

        // Assert - Valid expenses should be imported, invalid row skipped
        Assert.Equal(2, imported.Count);
    }

    #endregion
}
