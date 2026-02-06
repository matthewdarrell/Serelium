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
/// Tests for BudgetAnalysisService - analyzes budget breakdown by category type
/// </summary>
public class BudgetAnalysisServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly BudgetAnalysisService _analysisService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public BudgetAnalysisServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _analysisService = new BudgetAnalysisService(_unitOfWork);
        _categoryService = new CategoryService(_unitOfWork);
        _accountService = new AccountService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<Category> CreateCategoryAsync(string name, CategoryType type)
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

    private async Task<CheckingAccount> CreateAccountAsync(string name = "Checking", decimal balance = 5000m)
    {
        var account = new CheckingAccount { Name = name, Balance = balance };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task CreateExpenseAsync(int categoryId, int? accountId, string name, decimal amount, string frequency = "Monthly")
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = accountId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task CreateIncomeAsync(int categoryId, int? accountId, string name, decimal amount, string frequency = "Monthly")
    {
        var income = new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = accountId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task CreateTransferAsync(int categoryId, int? fromId, int? toId, string name, decimal amount, string frequency = "Monthly")
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
    }

    #endregion

    #region NormalizeToMonthly

    [Theory]
    [InlineData(100, "Monthly", 100)]
    [InlineData(100, "Weekly", 433.33)] // 100 * 52 / 12 = 433.33
    [InlineData(100, "Biweekly", 216.67)] // 100 * 26 / 12 = 216.67
    [InlineData(300, "Quarterly", 100)] // 300 / 3 = 100
    [InlineData(1200, "Yearly", 100)] // 1200 / 12 = 100
    public void NormalizeToMonthly_WithVariousFrequencies_ShouldCalculateCorrectly(
        double amount, string frequency, double expectedMonthly)
    {
        var result = _analysisService.NormalizeToMonthly((decimal)amount, frequency);
        Assert.Equal((decimal)expectedMonthly, Math.Round(result, 2));
    }

    [Fact]
    public void NormalizeToMonthly_WithNullFrequency_ShouldReturnOriginalAmount()
    {
        var result = _analysisService.NormalizeToMonthly(100m, null!);
        Assert.Equal(100m, result);
    }

    [Fact]
    public void NormalizeToMonthly_WithUnknownFrequency_ShouldReturnOriginalAmount()
    {
        var result = _analysisService.NormalizeToMonthly(100m, "Unknown");
        Assert.Equal(100m, result);
    }

    #endregion

    #region GetBudgetAnalysisAsync

    [Fact]
    public async Task UserViewsBudgetAnalysis_WithNoItems_ShouldReturnEmptyAnalysis()
    {
        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        Assert.Equal(0m, analysis.TotalMonthlyIncome);
        Assert.Equal(0m, analysis.TotalMonthlyAllocated);
        Assert.Equal(0m, analysis.RemainingIncome);
        Assert.Empty(analysis.Sections);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_WithIncomeAndExpenses_ShouldCalculateTotals()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var incomeCategory = await CreateCategoryAsync("Salary", CategoryType.Income);
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        var flexCategory = await CreateCategoryAsync("Food", CategoryType.Flexible);

        await CreateIncomeAsync(incomeCategory.Id, account.Id, "Salary", 5000m);
        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1500m);
        await CreateExpenseAsync(flexCategory.Id, account.Id, "Groceries", 500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        Assert.Equal(5000m, analysis.TotalMonthlyIncome);
        Assert.Equal(2000m, analysis.TotalMonthlyAllocated); // 1500 + 500
        Assert.Equal(3000m, analysis.RemainingIncome); // 5000 - 2000
        Assert.Equal(40m, analysis.TotalPercentageAllocated); // 2000/5000 * 100
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_ShouldGroupByCategoryType()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        var flexCategory = await CreateCategoryAsync("Food", CategoryType.Flexible);

        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1500m);
        await CreateExpenseAsync(flexCategory.Id, account.Id, "Groceries", 500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - Should have two sections
        Assert.Equal(2, analysis.Sections.Count);
        Assert.Contains(analysis.Sections, s => s.Type == CategoryType.Fixed);
        Assert.Contains(analysis.Sections, s => s.Type == CategoryType.Flexible);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_FixedSection_ShouldShowPercentageOfIncome()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var incomeCategory = await CreateCategoryAsync("Salary", CategoryType.Income);
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);

        await CreateIncomeAsync(incomeCategory.Id, account.Id, "Salary", 5000m);
        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        var fixedSection = analysis.Sections.First(s => s.Type == CategoryType.Fixed);
        Assert.Equal(1500m, fixedSection.SectionTotal);
        Assert.NotNull(fixedSection.PercentageOfIncome);
        Assert.Equal(30m, fixedSection.PercentageOfIncome!.Value); // 1500/5000 * 100
        Assert.False(fixedSection.IsExempt);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_ExemptSection_ShouldNotShowPercentage()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var exemptCategory = await CreateCategoryAsync("Mortgage", CategoryType.Exempt);

        await CreateExpenseAsync(exemptCategory.Id, account.Id, "Mortgage", 2000m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        var exemptSection = analysis.Sections.First(s => s.Type == CategoryType.Exempt);
        Assert.Null(exemptSection.PercentageOfIncome);
        Assert.True(exemptSection.IsExempt);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_ExemptItems_ShouldNotCountInAllocated()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var incomeCategory = await CreateCategoryAsync("Salary", CategoryType.Income);
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        var exemptCategory = await CreateCategoryAsync("Mortgage", CategoryType.Exempt);

        await CreateIncomeAsync(incomeCategory.Id, account.Id, "Salary", 5000m);
        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1000m);
        await CreateExpenseAsync(exemptCategory.Id, account.Id, "Mortgage", 2000m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - Exempt should not be counted in allocated
        Assert.Equal(1000m, analysis.TotalMonthlyAllocated); // Only Fixed, not Exempt
        Assert.Equal(4000m, analysis.RemainingIncome); // 5000 - 1000
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_WeeklyExpense_ShouldNormalizeToMonthly()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var fixedCategory = await CreateCategoryAsync("Groceries", CategoryType.Flexible);

        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Weekly Groceries", 100m, "Weekly");

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - Weekly $100 = ~$433.33/month
        var flexSection = analysis.Sections.First(s => s.Type == CategoryType.Flexible);
        var expectedMonthly = 100m * 52 / 12;
        Assert.Equal(expectedMonthly, flexSection.SectionTotal);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_MultipleCategoriesInSection_ShouldGroupCorrectly()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var rentCategory = await CreateCategoryAsync("Rent", CategoryType.Fixed);
        var insuranceCategory = await CreateCategoryAsync("Insurance", CategoryType.Fixed);

        await CreateExpenseAsync(rentCategory.Id, account.Id, "Monthly Rent", 1500m);
        await CreateExpenseAsync(insuranceCategory.Id, account.Id, "Car Insurance", 200m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - Fixed section should have 2 categories
        var fixedSection = analysis.Sections.First(s => s.Type == CategoryType.Fixed);
        Assert.Equal(2, fixedSection.Categories.Count);
        Assert.Equal(1700m, fixedSection.SectionTotal);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_InactiveItems_ShouldBeExcluded()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);

        // Create active expense
        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1500m);

        // Create inactive expense
        var inactiveExpense = new Expense
        {
            Name = "Old Lease",
            Amount = 1000m,
            CategoryId = fixedCategory.Id,
            PaymentAccountId = account.Id,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            IsActive = false
        };
        await _unitOfWork.Expenses.AddAsync(inactiveExpense);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - Only active expense counted
        Assert.Equal(1500m, analysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_WithTransfers_ShouldIncludeInAnalysis()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var savingsCategory = await CreateCategoryAsync("Savings", CategoryType.Savings);

        await CreateTransferAsync(savingsCategory.Id, account.Id, null, "Monthly Savings", 500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        var savingsSection = analysis.Sections.First(s => s.Type == CategoryType.Savings);
        Assert.Equal(500m, savingsSection.SectionTotal);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_IncomeSectionShouldNotShowPercentage()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var incomeCategory = await CreateCategoryAsync("Salary", CategoryType.Income);

        await CreateIncomeAsync(incomeCategory.Id, account.Id, "Salary", 5000m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        var incomeSection = analysis.Sections.First(s => s.Type == CategoryType.Income);
        Assert.Null(incomeSection.PercentageOfIncome);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_ZeroIncome_PercentageShouldBeZero()
    {
        // Arrange - No income, only expenses
        var account = await CreateAccountAsync();
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);

        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert
        Assert.Equal(0m, analysis.TotalMonthlyIncome);
        var fixedSection = analysis.Sections.First(s => s.Type == CategoryType.Fixed);
        Assert.Equal(0m, fixedSection.PercentageOfIncome);
    }

    #endregion
}
