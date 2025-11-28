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
/// Tests model real-world user behavior and workflows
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
        _projectionService = new ProjectionService(_unitOfWork);
        _categoryService = new CategoryService(_unitOfWork);
        _accountService = new AccountService(_unitOfWork);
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
            Balance = -currentBalance, // Balance is negative (debt)
            CreditLimit = creditLimit,
            CurrentBalance = currentBalance,
            StatementBalance = statementBalance,
            PaymentDate = 15,
            StatementDay = statementDay
        };
        return (CreditCardAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<Transaction> CreateTransactionAsync(
        int accountId,
        int categoryId,
        decimal amount,
        DateTime transactionDate,
        string description = "Test Transaction",
        string type = "Expense")
    {
        var transaction = new Transaction
        {
            AccountId = accountId,
            CategoryId = categoryId,
            Amount = amount,
            Description = description,
            TransactionType = type,
            TransactionDate = transactionDate,
            CreatedDate = DateTime.UtcNow
        };
        var created = await _unitOfWork.Transactions.AddAsync(transaction);
        await _unitOfWork.SaveChangesAsync();
        return created;
    }

    #endregion

    #region GetCashFlowProjectionAsync

    [Fact]
    public async Task UserViewsCashFlowProjection_WithFutureTransactions_ShouldShowRunningBalance()
    {
        // Arrange - User has an account with future transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 1000m);

        await CreateTransactionAsync(account.Id, category.Id, -200m, DateTime.Today.AddDays(5), "Rent");
        await CreateTransactionAsync(account.Id, category.Id, 1500m, DateTime.Today.AddDays(10), "Salary", "Income");
        await CreateTransactionAsync(account.Id, category.Id, -100m, DateTime.Today.AddDays(15), "Groceries");

        // Act - User views cash flow projection
        var projection = (await _projectionService.GetCashFlowProjectionAsync(30)).ToList();

        // Assert - Running balance should be calculated correctly
        Assert.Equal(3, projection.Count);

        // Initial balance: 1000
        // After Rent (-200): 800
        Assert.Equal(800m, projection[0].RunningBalance);

        // After Salary (+1500): 2300
        Assert.Equal(2300m, projection[1].RunningBalance);

        // After Groceries (-100): 2200
        Assert.Equal(2200m, projection[2].RunningBalance);
    }

    [Fact]
    public async Task UserViewsCashFlowProjection_WithMultipleAccounts_ShouldShowTotalBalance()
    {
        // Arrange - User has multiple accounts
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 2000m);
        var savings = await CreateCheckingAccountAsync("Savings", 5000m);

        await CreateTransactionAsync(checking.Id, category.Id, -500m, DateTime.Today.AddDays(5), "Bill");
        await CreateTransactionAsync(savings.Id, category.Id, -1000m, DateTime.Today.AddDays(10), "Transfer out");

        // Act - User views cash flow projection
        var projection = (await _projectionService.GetCashFlowProjectionAsync(30)).ToList();

        // Assert - Running balance should reflect all accounts
        Assert.Equal(2, projection.Count);

        // Total initial: 2000 + 5000 = 7000
        // After Bill: 6500
        Assert.Equal(6500m, projection[0].RunningBalance);

        // After Transfer: 5500
        Assert.Equal(5500m, projection[1].RunningBalance);
    }

    [Fact]
    public async Task UserViewsCashFlowProjection_WithNoTransactions_ShouldReturnEmpty()
    {
        // Arrange - User has accounts but no future transactions
        await CreateCheckingAccountAsync("Checking", 1000m);

        // Act - User views cash flow projection
        var projection = await _projectionService.GetCashFlowProjectionAsync(30);

        // Assert - Should return empty list
        Assert.Empty(projection);
    }

    [Fact]
    public async Task UserViewsCashFlowProjection_TransactionsAreOrdered()
    {
        // Arrange - User has transactions in random order
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 1000m);

        await CreateTransactionAsync(account.Id, category.Id, -100m, DateTime.Today.AddDays(15), "Third");
        await CreateTransactionAsync(account.Id, category.Id, -200m, DateTime.Today.AddDays(5), "First");
        await CreateTransactionAsync(account.Id, category.Id, -50m, DateTime.Today.AddDays(10), "Second");

        // Act - User views cash flow projection
        var projection = (await _projectionService.GetCashFlowProjectionAsync(30)).ToList();

        // Assert - Should be ordered by date
        Assert.Equal("First", projection[0].Description);
        Assert.Equal("Second", projection[1].Description);
        Assert.Equal("Third", projection[2].Description);
    }

    #endregion

    #region GetAccountProjectionAsync

    [Fact]
    public async Task UserViewsAccountProjection_ForCheckingAccount_ShouldCalculateRunningBalance()
    {
        // Arrange - User has a checking account with transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 2000m);

        await CreateTransactionAsync(account.Id, category.Id, -500m, DateTime.Today.AddDays(5), "Rent");
        await CreateTransactionAsync(account.Id, category.Id, 3000m, DateTime.Today.AddDays(10), "Paycheck", "Income");

        // Act - User views account projection
        var projection = (await _projectionService.GetAccountProjectionAsync(account.Id, 30)).ToList();

        // Assert - Running balance calculated correctly
        Assert.Equal(2, projection.Count);

        // Starting: 2000, after Rent: 1500
        Assert.Equal(1500m, projection[0].RunningBalance);

        // After Paycheck: 4500
        Assert.Equal(4500m, projection[1].RunningBalance);
    }

    [Fact]
    public async Task UserViewsAccountProjection_ForCreditCard_ShouldTrackAvailableCredit()
    {
        // Arrange - User has a credit card with transactions
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync("Chase", currentBalance: 500m, creditLimit: 5000m);

        // Charge (negative) increases debt
        await CreateTransactionAsync(card.Id, category.Id, -200m, DateTime.Today.AddDays(5), "Purchase");
        // Payment (positive) decreases debt
        await CreateTransactionAsync(card.Id, category.Id, 300m, DateTime.Today.AddDays(10), "Payment", "Transfer");

        // Act - User views account projection
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 30)).ToList();

        // Assert - Available credit should be calculated
        Assert.Equal(2, projection.Count);

        // Starting debt: 500, after charge (+200): 700, Available: 5000-700 = 4300
        Assert.Equal(4300m, projection[0].RunningBalance);

        // After payment (-300 from debt): 400, Available: 5000-400 = 4600
        Assert.Equal(4600m, projection[1].RunningBalance);
    }

    [Fact]
    public async Task UserViewsAccountProjection_ForNonExistentAccount_ShouldReturnEmpty()
    {
        // Act - User tries to view projection for non-existent account
        var projection = await _projectionService.GetAccountProjectionAsync(99999, 30);

        // Assert - Should return empty
        Assert.Empty(projection);
    }

    #endregion

    #region GetProjectedBalanceAsync

    [Fact]
    public async Task UserGetsProjectedBalance_ForCheckingAccount_ShouldCalculateCorrectly()
    {
        // Arrange - User has a checking account with future transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        await CreateTransactionAsync(account.Id, category.Id, -1000m, DateTime.Today.AddDays(5));
        await CreateTransactionAsync(account.Id, category.Id, -500m, DateTime.Today.AddDays(10));

        // Act - User gets projected balance at day 15
        var balance = await _projectionService.GetProjectedBalanceAsync(account.Id, DateTime.Today.AddDays(15));

        // Assert - Should be 5000 - 1000 - 500 = 3500
        Assert.Equal(3500m, balance);
    }

    [Fact]
    public async Task UserGetsProjectedBalance_ForCreditCard_ShouldReturnAvailableCredit()
    {
        // Arrange - User has a credit card
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync("Chase", currentBalance: 1000m, creditLimit: 5000m);

        // Charge increases debt
        await CreateTransactionAsync(card.Id, category.Id, -500m, DateTime.Today.AddDays(5));

        // Act - User gets projected balance (available credit)
        var balance = await _projectionService.GetProjectedBalanceAsync(card.Id, DateTime.Today.AddDays(10));

        // Assert - Debt: 1000 + 500 = 1500, Available: 5000 - 1500 = 3500
        Assert.Equal(3500m, balance);
    }

    [Fact]
    public async Task UserGetsProjectedBalance_ForNonExistentAccount_ShouldReturnZero()
    {
        // Act - User tries to get balance for non-existent account
        var balance = await _projectionService.GetProjectedBalanceAsync(99999, DateTime.Today.AddDays(30));

        // Assert - Should return 0
        Assert.Equal(0m, balance);
    }

    [Fact]
    public async Task UserGetsProjectedBalance_AtTargetDate_ShouldOnlyIncludeRelevantTransactions()
    {
        // Arrange - User has transactions before and after target date
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 2000m);

        await CreateTransactionAsync(account.Id, category.Id, -500m, DateTime.Today.AddDays(5));
        await CreateTransactionAsync(account.Id, category.Id, -300m, DateTime.Today.AddDays(15)); // After target

        // Act - User gets projected balance at day 10 (before second transaction)
        var balance = await _projectionService.GetProjectedBalanceAsync(account.Id, DateTime.Today.AddDays(10));

        // Assert - Should only include first transaction: 2000 - 500 = 1500
        Assert.Equal(1500m, balance);
    }

    #endregion

    #region GetUpcomingBillsAsync

    [Fact]
    public async Task UserViewsUpcomingBills_ShouldOnlyShowExpenses()
    {
        // Arrange - User has various transaction types
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await CreateTransactionAsync(account.Id, category.Id, -100m, DateTime.Today.AddDays(5), "Electric Bill", "Expense");
        await CreateTransactionAsync(account.Id, category.Id, 2000m, DateTime.Today.AddDays(10), "Salary", "Income");
        await CreateTransactionAsync(account.Id, category.Id, -500m, DateTime.Today.AddDays(15), "Savings Transfer", "Transfer");

        // Act - User views upcoming bills
        var bills = (await _projectionService.GetUpcomingBillsAsync(30)).ToList();

        // Assert - Should only show expenses
        Assert.Single(bills);
        Assert.Equal("Electric Bill", bills[0].Description);
        Assert.Equal("Expense", bills[0].Type);
    }

    [Fact]
    public async Task UserViewsUpcomingBills_ShouldRespectDaysAhead()
    {
        // Arrange - User has expenses at various dates
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await CreateTransactionAsync(account.Id, category.Id, -100m, DateTime.Today.AddDays(5), "Soon");
        await CreateTransactionAsync(account.Id, category.Id, -200m, DateTime.Today.AddDays(45), "Later");

        // Act - User views upcoming bills for next 30 days
        var bills = await _projectionService.GetUpcomingBillsAsync(30);

        // Assert - Should only show the one within 30 days
        Assert.Single(bills);
        Assert.Equal("Soon", bills.First().Description);
    }

    [Fact]
    public async Task UserViewsUpcomingBills_ShouldBeOrderedByDate()
    {
        // Arrange - User has bills in random order
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await CreateTransactionAsync(account.Id, category.Id, -100m, DateTime.Today.AddDays(15), "Third");
        await CreateTransactionAsync(account.Id, category.Id, -200m, DateTime.Today.AddDays(5), "First");
        await CreateTransactionAsync(account.Id, category.Id, -150m, DateTime.Today.AddDays(10), "Second");

        // Act - User views upcoming bills
        var bills = (await _projectionService.GetUpcomingBillsAsync(30)).ToList();

        // Assert - Should be ordered by date
        Assert.Equal("First", bills[0].Description);
        Assert.Equal("Second", bills[1].Description);
        Assert.Equal("Third", bills[2].Description);
    }

    #endregion

    #region WillAccountOverdraftAsync

    [Fact]
    public async Task UserChecksOverdraft_WhenBalanceGoesNegative_ShouldReturnTrue()
    {
        // Arrange - User has an account that will overdraft
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 500m);

        await CreateTransactionAsync(account.Id, category.Id, -600m, DateTime.Today.AddDays(10), "Big Bill");

        // Act - User checks if account will overdraft
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(account.Id, 30);

        // Assert - Should return true (500 - 600 = -100)
        Assert.True(willOverdraft);
    }

    [Fact]
    public async Task UserChecksOverdraft_WhenBalanceStaysPositive_ShouldReturnFalse()
    {
        // Arrange - User has an account with safe balance
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 1000m);

        await CreateTransactionAsync(account.Id, category.Id, -300m, DateTime.Today.AddDays(10));

        // Act - User checks if account will overdraft
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(account.Id, 30);

        // Assert - Should return false (1000 - 300 = 700)
        Assert.False(willOverdraft);
    }

    [Fact]
    public async Task UserChecksOverdraft_ForCreditCard_ShouldCheckAvailableCredit()
    {
        // Arrange - User has a credit card that will max out
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync("Chase", currentBalance: 4500m, creditLimit: 5000m);

        // Charge that will exceed limit
        await CreateTransactionAsync(card.Id, category.Id, -600m, DateTime.Today.AddDays(10), "Big Purchase");

        // Act - User checks if card will "overdraft" (exceed limit)
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(card.Id, 30);

        // Assert - Debt: 4500 + 600 = 5100, Available: 5000 - 5100 = -100
        Assert.True(willOverdraft);
    }

    [Fact]
    public async Task UserChecksOverdraft_ForNonExistentAccount_ShouldReturnFalse()
    {
        // Act - User checks non-existent account
        var willOverdraft = await _projectionService.WillAccountOverdraftAsync(99999, 30);

        // Assert - Should return false
        Assert.False(willOverdraft);
    }

    #endregion

    #region GetNextOverdraftDateAsync

    [Fact]
    public async Task UserGetsNextOverdraftDate_WhenOverdraftOccurs_ShouldReturnDate()
    {
        // Arrange - User has an account that will overdraft
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 500m);

        var overdraftDate = DateTime.Today.AddDays(10);
        await CreateTransactionAsync(account.Id, category.Id, -600m, overdraftDate, "Overdraft Transaction");

        // Act - User gets the next overdraft date
        var result = await _projectionService.GetNextOverdraftDateAsync(account.Id, 365);

        // Assert - Should return the date of the overdraft
        Assert.NotNull(result);
        Assert.Equal(overdraftDate.Date, result.Value.Date);
    }

    [Fact]
    public async Task UserGetsNextOverdraftDate_WhenNoOverdraft_ShouldReturnNull()
    {
        // Arrange - User has an account that stays positive
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 5000m);

        await CreateTransactionAsync(account.Id, category.Id, -100m, DateTime.Today.AddDays(10));

        // Act - User gets the next overdraft date
        var result = await _projectionService.GetNextOverdraftDateAsync(account.Id, 365);

        // Assert - Should return null (no overdraft)
        Assert.Null(result);
    }

    [Fact]
    public async Task UserGetsNextOverdraftDate_WithMultipleNegative_ShouldReturnFirst()
    {
        // Arrange - User has multiple overdrafts
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync("Checking", 200m);

        var firstOverdraft = DateTime.Today.AddDays(5);
        var secondOverdraft = DateTime.Today.AddDays(15);

        await CreateTransactionAsync(account.Id, category.Id, -300m, firstOverdraft, "First Overdraft");
        await CreateTransactionAsync(account.Id, category.Id, -100m, secondOverdraft, "Still Negative");

        // Act - User gets the next overdraft date
        var result = await _projectionService.GetNextOverdraftDateAsync(account.Id, 365);

        // Assert - Should return the first overdraft date
        Assert.NotNull(result);
        Assert.Equal(firstOverdraft.Date, result.Value.Date);
    }

    #endregion
}
