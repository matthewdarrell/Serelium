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
/// Tests for ProjectionService following user-centric testing philosophy
/// ProjectionService generates projections from recurring items (Expenses, Incomes, Transfers)
/// </summary>
public class ProjectionServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ProjectionService _projectionService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public ProjectionServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _projectionService = new ProjectionService(_unitOfWork, new PlanContextService());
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

    private async Task<CheckingAccount> CreateCheckingAccountAsync(string name = "Test Checking", decimal balance = 1000m)
    {
        var account = new CheckingAccount
        {
            Name = name,
            Balance = balance,
            Description = "Test checking account"
        };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<CreditCardAccount> CreateCreditCardAccountAsync(
        string name = "Test Credit Card",
        decimal currentBalance = 500m,
        decimal creditLimit = 5000m,
        int statementDay = 1,
        decimal statementBalance = 0m)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            Balance = -currentBalance,
            CreditLimit = creditLimit,
            CurrentBalance = currentBalance,
            StatementBalance = statementBalance,
            PaymentDate = 15,
            StatementDay = statementDay
        };
        return (CreditCardAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<Expense> CreateExpenseAsync(
        int categoryId,
        int? paymentAccountId,
        string name = "Test Expense",
        decimal amount = 100m,
        string frequency = "Monthly",
        DateTime? startDate = null)
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = paymentAccountId,
            StartDate = startDate ?? DateTime.UtcNow.Date.AddDays(5),
            Frequency = frequency,
            ExpenseType = "Fixed",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
        return expense;
    }

    private async Task<Income> CreateIncomeAsync(
        int categoryId,
        int? depositAccountId,
        string name = "Test Income",
        decimal amount = 2000m,
        string frequency = "Monthly",
        DateTime? startDate = null)
    {
        var income = new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = depositAccountId,
            StartDate = startDate ?? DateTime.UtcNow.Date.AddDays(10),
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
        return income;
    }

    private async Task<Transfer> CreateTransferAsync(
        int categoryId,
        int? fromAccountId,
        int? toAccountId,
        string name = "Test Transfer",
        decimal amount = 500m,
        string frequency = "Monthly",
        DateTime? startDate = null)
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromAccountId,
            ToAccountId = toAccountId,
            StartDate = startDate ?? DateTime.UtcNow.Date.AddDays(5),
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    #endregion

    #region GetCashFlowProjectionAsync

    [Fact]
    public async Task UserViewsCashFlowProjection_WithRecurringExpenseAndIncome_ShouldShowRunningBalance()
    {
        // Arrange - User has a checking account with recurring expense and income
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 1000m);

        var futureDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 200m, "Monthly", futureDate);
        await CreateIncomeAsync(category.Id, account.Id, "Salary", 1500m, "Monthly", futureDate.AddDays(5));

        // Act - User views cash flow projection
        var projection = (await _projectionService.GetCashFlowProjectionAsync(30)).ToList();

        // Assert - Should have entries from recurring items
        Assert.True(projection.Count >= 2, $"Expected at least 2 projection items, got {projection.Count}");

        var firstExpense = projection.First(p => p.Description == "Rent");
        Assert.Equal(-200m, firstExpense.Amount);

        var firstIncome = projection.First(p => p.Description == "Salary");
        Assert.Equal(1500m, firstIncome.Amount);
    }

    [Fact]
    public async Task UserViewsCashFlowProjection_WithNoRecurringItems_ShouldReturnEmpty()
    {
        // Arrange - User has accounts but no recurring items
        await CreateCheckingAccountAsync("Checking", 1000m);

        // Act
        var projection = await _projectionService.GetCashFlowProjectionAsync(30);

        // Assert
        Assert.Empty(projection);
    }

    [Fact]
    public async Task UserViewsCashFlowProjection_TransactionsAreOrdered()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 1000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Third", 100m, "Monthly", baseDate.AddDays(10));
        await CreateExpenseAsync(category.Id, account.Id, "First", 200m, "Monthly", baseDate);
        await CreateExpenseAsync(category.Id, account.Id, "Second", 50m, "Monthly", baseDate.AddDays(5));

        // Act
        var projection = (await _projectionService.GetCashFlowProjectionAsync(30)).ToList();

        // Assert - Should be ordered by date
        Assert.True(projection.Count >= 3);
        var descriptions = projection.Select(p => p.Description).ToList();
        var firstIdx = descriptions.IndexOf("First");
        var secondIdx = descriptions.IndexOf("Second");
        var thirdIdx = descriptions.IndexOf("Third");
        Assert.True(firstIdx < secondIdx, "First should come before Second");
        Assert.True(secondIdx < thirdIdx, "Second should come before Third");
    }

    [Fact]
    public async Task UserViewsCashFlowProjection_WithMultipleAccounts_ShouldShowTotalBalance()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 2000m);
        var savings = await CreateCheckingAccountAsync("Savings", 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, checking.Id, "Bill", 500m, "Monthly", baseDate);
        await CreateExpenseAsync(category.Id, savings.Id, "Transfer out", 1000m, "Monthly", baseDate.AddDays(5));

        // Act
        var projection = (await _projectionService.GetCashFlowProjectionAsync(30)).ToList();

        // Assert - Running balance should reflect all accounts
        Assert.True(projection.Count >= 2);

        // Total initial: 2000 + 5000 = 7000, after Bill: 6500
        var billItem = projection.First(p => p.Description == "Bill");
        Assert.Equal(6500m, billItem.RunningBalance);
    }

    #endregion

    #region GetAccountProjectionAsync

    [Fact]
    public async Task UserViewsAccountProjection_ForCheckingAccount_ShouldCalculateRunningBalance()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 2000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Rent", 500m, "Monthly", baseDate);
        await CreateIncomeAsync(category.Id, account.Id, "Paycheck", 3000m, "Monthly", baseDate.AddDays(5));

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(account.Id, 30)).ToList();

        // Assert
        Assert.True(projection.Count >= 2);

        var rentItem = projection.First(p => p.Description == "Rent");
        Assert.Equal(1500m, rentItem.RunningBalance); // 2000 - 500

        var paycheckItem = projection.First(p => p.Description == "Paycheck");
        Assert.Equal(4500m, paycheckItem.RunningBalance); // 1500 + 3000
    }

    [Fact]
    public async Task UserViewsAccountProjection_ForCreditCard_ShouldTrackAvailableCredit()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync("Chase", currentBalance: 500m, creditLimit: 5000m);
        var checking = await CreateCheckingAccountAsync("Checking", 10000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, card.Id, "Purchase", 200m, "Monthly", baseDate);
        await CreateTransferAsync(category.Id, checking.Id, card.Id, "Payment", 300m, "Monthly", baseDate.AddDays(5));

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 30)).ToList();

        // Assert
        Assert.True(projection.Count >= 2);

        // Starting debt: 500, after charge (+200): 700, Available: 5000-700 = 4300
        var purchaseItem = projection.First(p => p.Description == "Purchase");
        Assert.Equal(4300m, purchaseItem.RunningBalance);

        // After payment (-300 from debt): 400, Available: 5000-400 = 4600
        var paymentItem = projection.First(p => p.Description == "Payment");
        Assert.Equal(4600m, paymentItem.RunningBalance);
    }

    [Fact]
    public async Task UserViewsAccountProjection_ForNonExistentAccount_ShouldReturnEmpty()
    {
        var projection = await _projectionService.GetAccountProjectionAsync(99999, 30);
        Assert.Empty(projection);
    }

    #endregion

    #region GetProjectedBalanceAsync

    [Fact]
    public async Task UserGetsProjectedBalance_ForCheckingAccount_ShouldCalculateCorrectly()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(3);
        await CreateExpenseAsync(category.Id, account.Id, "Bill1", 1000m, "Monthly", baseDate);
        await CreateExpenseAsync(category.Id, account.Id, "Bill2", 500m, "Monthly", baseDate.AddDays(3));

        // Act - Get balance after both bills
        var balance = await _projectionService.GetProjectedBalanceAsync(account.Id, DateTime.UtcNow.Date.AddDays(15));

        // Assert - Should be 5000 - 1000 - 500 = 3500
        Assert.Equal(3500m, balance);
    }

    [Fact]
    public async Task UserGetsProjectedBalance_ForCreditCard_ShouldReturnAvailableCredit()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync("Chase", currentBalance: 1000m, creditLimit: 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(3);
        await CreateExpenseAsync(category.Id, card.Id, "Charge", 500m, "Monthly", baseDate);

        // Act
        var balance = await _projectionService.GetProjectedBalanceAsync(card.Id, DateTime.UtcNow.Date.AddDays(10));

        // Assert - Debt: 1000 + 500 = 1500, Available: 5000 - 1500 = 3500
        Assert.Equal(3500m, balance);
    }

    [Fact]
    public async Task UserGetsProjectedBalance_ForNonExistentAccount_ShouldReturnZero()
    {
        var balance = await _projectionService.GetProjectedBalanceAsync(99999, DateTime.UtcNow.Date.AddDays(30));
        Assert.Equal(0m, balance);
    }

    [Fact]
    public async Task UserGetsProjectedBalance_AtTargetDate_ShouldOnlyIncludeRelevantTransactions()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 2000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(3);
        await CreateExpenseAsync(category.Id, account.Id, "Soon", 500m, "Monthly", baseDate);
        await CreateExpenseAsync(category.Id, account.Id, "Later", 300m, "Monthly", baseDate.AddDays(20));

        // Act - Get balance at day 10 (before second expense)
        var balance = await _projectionService.GetProjectedBalanceAsync(account.Id, DateTime.UtcNow.Date.AddDays(10));

        // Assert - Should only include first expense: 2000 - 500 = 1500
        Assert.Equal(1500m, balance);
    }

    #endregion

    #region GetUpcomingBillsAsync

    [Fact]
    public async Task UserViewsUpcomingBills_ShouldOnlyShowExpenses()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Electric Bill", 100m, "Monthly", baseDate);
        await CreateIncomeAsync(category.Id, account.Id, "Salary", 2000m, "Monthly", baseDate.AddDays(5));

        // Act
        var bills = (await _projectionService.GetUpcomingBillsAsync(30)).ToList();

        // Assert - Should only show expenses
        Assert.Single(bills);
        Assert.Equal("Electric Bill", bills[0].Description);
        Assert.Equal("Expense", bills[0].Type);
    }

    [Fact]
    public async Task UserViewsUpcomingBills_ShouldRespectDaysAhead()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Soon", 100m, "Yearly", baseDate);
        await CreateExpenseAsync(category.Id, account.Id, "Later", 200m, "Yearly", baseDate.AddDays(45));

        // Act - View upcoming bills for next 30 days
        var bills = await _projectionService.GetUpcomingBillsAsync(30);

        // Assert - Should only show the one within 30 days
        Assert.Single(bills);
        Assert.Equal("Soon", bills.First().Description);
    }

    [Fact]
    public async Task UserViewsUpcomingBills_ShouldBeOrderedByDate()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var baseDate = DateTime.UtcNow.Date.AddDays(3);
        await CreateExpenseAsync(category.Id, account.Id, "Third", 100m, "Yearly", baseDate.AddDays(10));
        await CreateExpenseAsync(category.Id, account.Id, "First", 200m, "Yearly", baseDate);
        await CreateExpenseAsync(category.Id, account.Id, "Second", 150m, "Yearly", baseDate.AddDays(5));

        // Act
        var bills = (await _projectionService.GetUpcomingBillsAsync(30)).ToList();

        // Assert - Should be ordered by date
        Assert.Equal(3, bills.Count);
        Assert.Equal("First", bills[0].Description);
        Assert.Equal("Second", bills[1].Description);
        Assert.Equal("Third", bills[2].Description);
    }

    [Fact]
    public async Task UserViewsUpcomingBills_EveryThreeWeeks_SpacesOccurrences21DaysApart()
    {
        // Arrange - an autoship expense that recurs every 3 weeks
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var startDate = DateTime.UtcNow.Date.AddDays(2);
        var expense = new Expense
        {
            Name = "Autoship",
            Amount = 50m,
            CategoryId = category.Id,
            PaymentAccountId = account.Id,
            StartDate = startDate,
            Frequency = "Weekly",
            FrequencyInterval = 3,
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();

        // Act - 90-day window should hold several occurrences
        var bills = (await _projectionService.GetUpcomingBillsAsync(90))
            .Where(b => b.Description == "Autoship")
            .OrderBy(b => b.Date)
            .ToList();

        // Assert - consecutive occurrences are exactly 21 days apart
        Assert.True(bills.Count >= 4, $"Expected at least 4 occurrences, got {bills.Count}");
        for (int i = 1; i < bills.Count; i++)
        {
            Assert.Equal(21, (bills[i].Date.Date - bills[i - 1].Date.Date).TotalDays);
        }
    }

    #endregion

    #region WillAccountOverdraftAsync

    [Fact]
    public async Task UserChecksOverdraft_WhenBalanceGoesNegative_ShouldReturnTrue()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 500m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Big Bill", 600m, "Monthly", baseDate);

        // Act
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(account.Id, 30);

        // Assert - Should return true (500 - 600 = -100)
        Assert.True(willOverdraft);
    }

    [Fact]
    public async Task UserChecksOverdraft_WhenBalanceStaysPositive_ShouldReturnFalse()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 1000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Small Bill", 300m, "Monthly", baseDate);

        // Act
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(account.Id, 30);

        // Assert - Should return false (1000 - 300 = 700)
        Assert.False(willOverdraft);
    }

    [Fact]
    public async Task UserChecksOverdraft_ForCreditCard_ShouldCheckAvailableCredit()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync("Chase", currentBalance: 4500m, creditLimit: 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, card.Id, "Big Purchase", 600m, "Monthly", baseDate);

        // Act
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(card.Id, 30);

        // Assert - Debt: 4500 + 600 = 5100, Available: 5000 - 5100 = -100
        Assert.True(willOverdraft);
    }

    [Fact]
    public async Task UserChecksOverdraft_ForNonExistentAccount_ShouldReturnFalse()
    {
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(99999, 30);
        Assert.False(willOverdraft);
    }

    #endregion

    #region GetNextOverdraftDateAsync

    [Fact]
    public async Task UserGetsNextOverdraftDate_WhenOverdraftOccurs_ShouldReturnDate()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 500m);

        var overdraftDate = DateTime.UtcNow.Date.AddDays(10);
        await CreateExpenseAsync(category.Id, account.Id, "Overdraft Bill", 600m, "Monthly", overdraftDate);

        // Act
        var result = await _projectionService.GetNextOverdraftDateAsync(account.Id, 365);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(overdraftDate.Date, result.Value.Date);
    }

    [Fact]
    public async Task UserGetsNextOverdraftDate_WhenNoOverdraft_ShouldReturnNull()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "Small Bill", 100m, "Monthly", baseDate);

        // Act
        var result = await _projectionService.GetNextOverdraftDateAsync(account.Id, 30);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task UserGetsNextOverdraftDate_WithMultipleExpenses_ShouldReturnFirst()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 200m);

        var firstOverdraft = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, account.Id, "First Overdraft", 300m, "Monthly", firstOverdraft);

        // Act
        var result = await _projectionService.GetNextOverdraftDateAsync(account.Id, 365);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(firstOverdraft.Date, result.Value.Date);
    }

    #endregion

    #region SkipProjectedItemAsync

    [Fact]
    public async Task UserSkipsExpense_ShouldExcludeFromProjection()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var expense = await CreateExpenseAsync(category.Id, account.Id, "Skip Me", 500m, "Monthly", baseDate);

        // Act - Skip the expense occurrence
        await _projectionService.SkipProjectedItemAsync("Expense", expense.Id, baseDate, null, "Vacation");

        var projection = (await _projectionService.GetAccountProjectionAsync(account.Id, 30)).ToList();

        // Assert - The skipped occurrence should not appear
        var skippedItems = projection.Where(p => p.Description == "Skip Me" && p.Date.Date == baseDate.Date).ToList();
        Assert.Empty(skippedItems);
    }

    [Fact]
    public async Task UserSkipsExpense_ThenUnskips_ShouldIncludeAgain()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var expense = await CreateExpenseAsync(category.Id, account.Id, "Toggle Me", 500m, "Monthly", baseDate);

        // Act
        await _projectionService.SkipProjectedItemAsync("Expense", expense.Id, baseDate);
        await _projectionService.UnskipProjectedItemAsync("Expense", expense.Id, baseDate);

        var projection = (await _projectionService.GetAccountProjectionAsync(account.Id, 30)).ToList();

        // Assert - The occurrence should be back
        var items = projection.Where(p => p.Description == "Toggle Me" && p.Date.Date == baseDate.Date).ToList();
        Assert.Single(items);
    }

    [Fact]
    public async Task UserSkipsSameItemTwice_ShouldNotCreateDuplicate()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var expense = await CreateExpenseAsync(category.Id, account.Id, "Double Skip", 500m, "Monthly", baseDate);

        // Act
        await _projectionService.SkipProjectedItemAsync("Expense", expense.Id, baseDate);
        await _projectionService.SkipProjectedItemAsync("Expense", expense.Id, baseDate);

        // Assert
        var exceptions = (await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync()).ToList();
        Assert.Single(exceptions);
    }

    #endregion

    #region Expense Without Account

    [Fact]
    public async Task UserHasExpenseWithoutAccount_ShouldNotAppearInProjection()
    {
        // Arrange
        var category = await CreateCategoryAsync();

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, null, "Unlinked", 100m, "Monthly", baseDate);

        // Act
        var projection = await _projectionService.GetCashFlowProjectionAsync(30);

        // Assert
        Assert.Empty(projection);
    }

    #endregion

    #region Transfer Projections

    [Fact]
    public async Task UserHasTransfer_ShouldCreateDebitAndCreditEntries()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateTransferAsync(category.Id, checking.Id, savings.Id, "Monthly Savings", 500m, "Monthly", baseDate);

        // Act
        var checkingProjection = (await _projectionService.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        var savingsProjection = (await _projectionService.GetAccountProjectionAsync(savings.Id, 30)).ToList();

        // Assert - Checking should have a debit
        var debit = checkingProjection.FirstOrDefault(p => p.Description == "Monthly Savings");
        Assert.NotNull(debit);
        Assert.Equal(-500m, debit.Amount);

        // Savings should have a credit
        var credit = savingsProjection.FirstOrDefault(p => p.Description == "Monthly Savings");
        Assert.NotNull(credit);
        Assert.Equal(500m, credit.Amount);
    }

    [Fact]
    public async Task UserHasTransferWithMissingAccount_ShouldNotAppear()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);

        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateTransferAsync(category.Id, null, savings.Id, "Incomplete", 500m, "Monthly", baseDate);

        // Act
        var projection = await _projectionService.GetCashFlowProjectionAsync(30);

        // Assert
        Assert.Empty(projection);
    }

    #endregion

    #region Stale-Cache Regression — AsNoTracking on Projection Reads

    /// <summary>
    /// Regression for the stale-projection bug: when AccountService and ProjectionService run with
    /// separate DbContexts (Transient DI in Blazor Server), a balance update through AccountService
    /// must not return cached pre-update values from ProjectionService's identity map. ProjectionService
    /// reads via AsNoTracking so every call sees fresh DB state.
    /// </summary>
    [Fact]
    public async Task BalanceUpdatedThroughSeparateUnitOfWork_NextProjectionReflectsNewBalance()
    {
        // Arrange — two DbContexts sharing the same InMemory database
        var dbName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        // Seed via ctx0
        using var seedCtx = new BudgetDbContext(options);
        var seedUoW = new UnitOfWork(seedCtx);
        var seedAccountService = new AccountService(seedUoW, new PlanContextService(), new PlanOverlayService());
        var account = await seedAccountService.CreateAccountAsync(new CheckingAccount
        {
            Name = "Chase", Balance = 1000m, IsActive = true
        });

        // ProjectionService gets its own DbContext (mimics Transient DI)
        using var projCtx = new BudgetDbContext(options);
        var projUoW = new UnitOfWork(projCtx);
        var projectionService = new ProjectionService(projUoW, new PlanContextService());

        // First read — caches the Account in projCtx's identity map if we'd used tracked reads
        var balanceBefore = await projectionService.GetProjectedBalanceAsync(account.Id, DateTime.UtcNow.Date.AddDays(30));
        Assert.Equal(1000m, balanceBefore);

        // AccountService writes through ITS OWN DbContext (different from projCtx)
        using var acctCtx = new BudgetDbContext(options);
        var acctUoW = new UnitOfWork(acctCtx);
        var accountService = new AccountService(acctUoW, new PlanContextService(), new PlanOverlayService());
        var fetched = await accountService.GetAccountByIdAsync(account.Id);
        fetched!.Balance = 2500m;
        await accountService.UpdateAccountAsync(fetched);

        // ProjectionService re-reads — must see $2500, not the cached $1000
        var balanceAfter = await projectionService.GetProjectedBalanceAsync(account.Id, DateTime.UtcNow.Date.AddDays(30));
        Assert.Equal(2500m, balanceAfter);
    }

    #endregion
}
