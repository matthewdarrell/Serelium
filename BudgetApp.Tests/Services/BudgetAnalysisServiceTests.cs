using BudgetApp.Application.DTOs;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for BudgetAnalysisService - analyzes budget breakdown by category type
/// </summary>
public class BudgetAnalysisServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PlanContextService _planContext = new();
    private readonly PlanOverlayService _overlay = new();
    private readonly BudgetAnalysisService _analysisService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;
    private readonly ExpenseService _expenseService;
    private readonly IncomeService _incomeService;
    private readonly TransferService _transferService;

    public BudgetAnalysisServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _expenseService = new ExpenseService(_unitOfWork, _planContext, _overlay);
        _incomeService = new IncomeService(_unitOfWork, _planContext, _overlay);
        _transferService = new TransferService(_unitOfWork, _planContext, _overlay);
        _categoryService = new CategoryService(_unitOfWork, _planContext);
        _accountService = new AccountService(_unitOfWork, _planContext, _overlay);
        var projection = new ProjectionService(_unitOfWork, _planContext, _overlay);
        _analysisService = new BudgetAnalysisService(
            _expenseService, _incomeService, _transferService, _accountService, _categoryService,
            new DynamicTransferAmountResolver(projection));
    }

    private void SwitchToPlan(int? planId, string name = "Plan")
    {
        _context.SetPlanContext(planId);
        _planContext.SetActivePlan(planId, planId.HasValue ? name : null);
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

    [Fact]
    public void NormalizeToMonthly_WithInterval_DividesByInterval()
    {
        // Every 2 months at $100 = $50/month
        Assert.Equal(50m, _analysisService.NormalizeToMonthly(100m, "Monthly", 2));
    }

    #endregion

    #region Interval-aware analysis pipeline

    [Fact]
    public async Task UserViewsAnalysis_ExpenseEveryTwoMonths_NormalizesToHalfMonthly()
    {
        // Arrange - a $100 expense that recurs every 2 months
        var expenseCategory = await CreateCategoryAsync("Subscriptions", CategoryType.Fixed);
        var account = await CreateAccountAsync();
        var expense = new Expense
        {
            Name = "Autoship",
            Amount = 100m,
            CategoryId = expenseCategory.Id,
            PaymentAccountId = account.Id,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            FrequencyInterval = 2,
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - monthly-equivalent is $50, not $100
        var section = analysis.Sections.Single(s => s.Type == CategoryType.Fixed);
        var item = section.Categories.SelectMany(c => c.Items).Single(i => i.Name == "Autoship");
        Assert.Equal(50m, item.MonthlyAmount);
        Assert.Equal(50m, section.SectionTotal);
        // The interval must reach the DTO so the UI can describe it as "Every 2 months".
        Assert.Equal(2, item.FrequencyInterval);
    }

    #endregion

    #region GetBudgetAnalysisAsync

    [Fact]
    public async Task UserViewsAnalysis_CategoryUsedByExpenseAndTransfer_ShouldNotDuplicateCategory()
    {
        // Arrange - reproduce the production DI setup where each entity service gets its
        // OWN DbContext (DbContextFactory pattern). All contexts share one InMemory database
        // name, so they read the same rows but each has its own identity map. A category used
        // by both an Expense and a Transfer therefore materializes as two distinct Category
        // instances - the exact condition that previously split it into duplicate groups.
        var dbName = Guid.NewGuid().ToString();
        DbContextOptions<BudgetDbContext> BuildOptions() =>
            new DbContextOptionsBuilder<BudgetDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;

        var planContext = new PlanContextService();
        var overlay = new PlanOverlayService();

        // Seed one category plus an expense and a transfer that both reference it.
        using (var seedContext = new BudgetDbContext(BuildOptions()))
        {
            var seedUow = new UnitOfWork(seedContext);
            var category = new Category
            {
                Name = "Credit Card Repayment",
                Type = CategoryType.Flexible,
                Color = "#123456",
                IsActive = true
            };
            await seedUow.Categories.AddAsync(category);
            await seedUow.SaveChangesAsync();

            await seedUow.Expenses.AddAsync(new Expense
            {
                Name = "CC Interest",
                Amount = 100m,
                CategoryId = category.Id,
                StartDate = DateTime.UtcNow.Date,
                Frequency = "Monthly",
                IsActive = true
            });
            await seedUow.Transfers.AddAsync(new Transfer
            {
                Name = "CC Payment",
                Amount = 200m,
                CategoryId = category.Id,
                StartDate = DateTime.UtcNow.Date,
                Frequency = "Monthly",
                IsActive = true
            });
            await seedUow.SaveChangesAsync();
        }

        // Each entity service is backed by its own context/identity map.
        var expenseService = new ExpenseService(new UnitOfWork(new BudgetDbContext(BuildOptions())), planContext, overlay);
        var incomeService = new IncomeService(new UnitOfWork(new BudgetDbContext(BuildOptions())), planContext, overlay);
        var transferService = new TransferService(new UnitOfWork(new BudgetDbContext(BuildOptions())), planContext, overlay);
        var accountService = new AccountService(new UnitOfWork(new BudgetDbContext(BuildOptions())), planContext, overlay);
        var categoryService = new CategoryService(new UnitOfWork(new BudgetDbContext(BuildOptions())), planContext);
        var projection = new ProjectionService(new UnitOfWork(new BudgetDbContext(BuildOptions())), planContext, overlay);
        var analysisService = new BudgetAnalysisService(
            expenseService, incomeService, transferService, accountService, categoryService,
            new DynamicTransferAmountResolver(projection));

        // Act
        var analysis = await analysisService.GetBudgetAnalysisAsync();

        // Assert - the category appears exactly once, combining both items.
        var section = analysis.Sections.Single(s => s.Type == CategoryType.Flexible);
        var group = Assert.Single(section.Categories);
        Assert.Equal("Credit Card Repayment", group.CategoryName);
        Assert.Equal(2, group.Items.Count);
        Assert.Contains(group.Items, i => i.Name == "CC Interest");
        Assert.Contains(group.Items, i => i.Name == "CC Payment");
    }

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

    #region Percentage Of Income — Category and Item

    [Fact]
    public async Task UserViewsBudgetAnalysis_CategoryAndItem_ShowPercentageOfIncome()
    {
        // Arrange - 5000 income, 1000 in Rent category, 500 in Insurance category
        var account = await CreateAccountAsync();
        var incomeCat = await CreateCategoryAsync("Salary", CategoryType.Income);
        var rentCat = await CreateCategoryAsync("Rent", CategoryType.Fixed);
        var insCat = await CreateCategoryAsync("Insurance", CategoryType.Fixed);

        await CreateIncomeAsync(incomeCat.Id, account.Id, "Salary", 5000m);
        await CreateExpenseAsync(rentCat.Id, account.Id, "Apartment", 1000m);
        await CreateExpenseAsync(insCat.Id, account.Id, "Car Insurance", 500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();
        var fixedSection = analysis.Sections.First(s => s.Type == CategoryType.Fixed);
        var rentGroup = fixedSection.Categories.First(c => c.CategoryName == "Rent");
        var insGroup = fixedSection.Categories.First(c => c.CategoryName == "Insurance");

        // Assert - category-level percentages
        Assert.Equal(20m, rentGroup.PercentageOfIncome); // 1000/5000
        Assert.Equal(10m, insGroup.PercentageOfIncome);  // 500/5000

        // Item-level percentages
        Assert.Equal(20m, rentGroup.Items.Single().PercentageOfIncome);
        Assert.Equal(10m, insGroup.Items.Single().PercentageOfIncome);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_IncomeAndExempt_OmitCategoryAndItemPercentage()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var incomeCat = await CreateCategoryAsync("Salary", CategoryType.Income);
        var exemptCat = await CreateCategoryAsync("Mortgage", CategoryType.Exempt);

        await CreateIncomeAsync(incomeCat.Id, account.Id, "Salary", 5000m);
        await CreateExpenseAsync(exemptCat.Id, account.Id, "Mortgage", 1500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();
        var incomeGroup = analysis.Sections.First(s => s.Type == CategoryType.Income).Categories.Single();
        var exemptGroup = analysis.Sections.First(s => s.Type == CategoryType.Exempt).Categories.Single();

        // Assert - null at category and item level (matches section convention)
        Assert.Null(incomeGroup.PercentageOfIncome);
        Assert.Null(incomeGroup.Items.Single().PercentageOfIncome);
        Assert.Null(exemptGroup.PercentageOfIncome);
        Assert.Null(exemptGroup.Items.Single().PercentageOfIncome);
    }

    [Fact]
    public async Task UserViewsBudgetAnalysis_ZeroIncome_CategoryAndItemPercentageAreZero()
    {
        // Arrange - no income, only expense
        var account = await CreateAccountAsync();
        var fixedCat = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        await CreateExpenseAsync(fixedCat.Id, account.Id, "Rent", 1500m);

        // Act
        var analysis = await _analysisService.GetBudgetAnalysisAsync();
        var group = analysis.Sections.First(s => s.Type == CategoryType.Fixed).Categories.Single();

        // Assert - zero rather than divide-by-zero (matches section convention)
        Assert.Equal(0m, group.PercentageOfIncome);
        Assert.Equal(0m, group.Items.Single().PercentageOfIncome);
    }

    #endregion

    #region Plan Context

    private async Task<BudgetPlan> CreatePlanAsync(string name = "My Plan")
    {
        var plan = new BudgetPlan { Name = name, IsActive = true, CreatedDate = DateTime.UtcNow };
        await _unitOfWork.BudgetPlans.AddAsync(plan);
        await _unitOfWork.SaveChangesAsync();
        return plan;
    }

    [Fact]
    public async Task UserCreatesPlanWithExpenseAmountOverride_AnalysisReflectsOverride()
    {
        // Arrange - real budget has Rent at $100/mo
        var account = await CreateAccountAsync();
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 100m);

        var plan = await CreatePlanAsync();

        // Switch to plan context THEN fetch — overlay returns a merged clone, safe to mutate
        SwitchToPlan(plan.Id);
        var planRent = (await _expenseService.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        planRent.Amount = 150m;
        await _expenseService.UpdateExpenseAsync(planRent);

        // Act - analysis in plan context
        var planAnalysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - plan view sees $150
        var planFixed = planAnalysis.Sections.First(s => s.Type == CategoryType.Fixed);
        Assert.Equal(150m, planFixed.SectionTotal);

        // Switch back to real budget
        SwitchToPlan(null);
        var realAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        var realFixed = realAnalysis.Sections.First(s => s.Type == CategoryType.Fixed);
        Assert.Equal(100m, realFixed.SectionTotal);
    }

    [Fact]
    public async Task UserTombstonesExpenseInPlan_AnalysisExcludesIt()
    {
        // Arrange - real expense
        var account = await CreateAccountAsync();
        var fixedCategory = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        await CreateExpenseAsync(fixedCategory.Id, account.Id, "Rent", 1500m);

        var realRent = (await _expenseService.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        var plan = await CreatePlanAsync();

        // Switch to plan and delete (creates tombstone)
        SwitchToPlan(plan.Id);
        await _expenseService.DeleteExpenseAsync(realRent.Id);

        // Act - analysis in plan context
        var planAnalysis = await _analysisService.GetBudgetAnalysisAsync();

        // Assert - plan view has no Fixed section (expense tombstoned)
        Assert.DoesNotContain(planAnalysis.Sections, s => s.Type == CategoryType.Fixed);

        // Real budget still sees it
        SwitchToPlan(null);
        var realAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        var realFixed = realAnalysis.Sections.First(s => s.Type == CategoryType.Fixed);
        Assert.Equal(1500m, realFixed.SectionTotal);
    }

    [Fact]
    public async Task UserAddsPlanOnlyIncome_AnalysisIncludesItOnlyInPlan()
    {
        // Arrange - empty real budget
        var account = await CreateAccountAsync();
        var incomeCategory = await CreateCategoryAsync("Salary", CategoryType.Income);
        var plan = await CreatePlanAsync();

        // Switch to plan, create plan-only income via the service so it's tagged with BudgetPlanId
        SwitchToPlan(plan.Id);
        await _incomeService.CreateIncomeAsync(new Income
        {
            Name = "Side Gig",
            Amount = 2000m,
            CategoryId = incomeCategory.Id,
            DepositAccountId = account.Id,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            IsActive = true
        });

        // Act - analysis in plan sees the new income
        var planAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        Assert.Equal(2000m, planAnalysis.TotalMonthlyIncome);

        // Real budget doesn't
        SwitchToPlan(null);
        var realAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        Assert.Equal(0m, realAnalysis.TotalMonthlyIncome);
    }

    #endregion

    #region Loans and ended items

    private async Task<LoanAccount> CreateLoanAsync(
        string name = "SoFi Personal Loan",
        decimal balance = 49000m,
        decimal payment = 1076m,
        bool isActive = true,
        int? paymentAccountId = null,
        DateTime? maturityDate = null)
    {
        var loan = new LoanAccount
        {
            Name = name,
            LoanBalance = balance,
            Balance = -balance,
            MonthlyPayment = payment,
            InterestRate = 8m,
            PaymentDay = 15,
            PaymentAccountId = paymentAccountId,
            MaturityDate = maturityDate,
            IsActive = true
        };
        var created = (LoanAccount)await _accountService.CreateAccountAsync(loan);
        if (!isActive)
        {
            created.IsActive = false;
            await _accountService.UpdateAccountAsync(created);
        }
        return created;
    }

    private static List<BudgetItemDto> AllItems(BudgetAnalysisDto analysis) =>
        analysis.Sections.SelectMany(s => s.Categories).SelectMany(c => c.Items).ToList();

    [Fact]
    public async Task UserViewsAnalysis_ActiveLoan_AppearsUnderLoanRepaymentCategoryInFixed()
    {
        var account = await CreateAccountAsync();
        var loanCategory = await CreateCategoryAsync("Loan Repayment", CategoryType.Fixed);
        var loan = await CreateLoanAsync(paymentAccountId: account.Id);
        var income = await CreateCategoryAsync("Salary", CategoryType.Income);
        await CreateIncomeAsync(income.Id, account.Id, "Paycheck", 10760m);

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var section = analysis.Sections.Single(s => s.Type == CategoryType.Fixed);
        var group = Assert.Single(section.Categories);
        Assert.Equal(loanCategory.Id, group.CategoryId);
        Assert.Equal("Loan Repayment", group.CategoryName);
        var item = Assert.Single(group.Items);
        Assert.Equal(loan.Id, item.Id);
        Assert.Equal("SoFi Personal Loan", item.Name);
        Assert.Equal("Loan payment", item.Description);
        Assert.Equal(1076m, item.OriginalAmount);
        Assert.Equal("Monthly", item.OriginalFrequency);
        Assert.Null(item.FrequencyInterval);
        Assert.Equal(1076m, item.MonthlyAmount);
        Assert.Equal("Loan", item.ItemType);
        Assert.Equal(1076m, analysis.TotalMonthlyAllocated);
        Assert.Equal(10m, item.PercentageOfIncome);
    }

    [Fact]
    public async Task UserViewsAnalysis_LoanWithoutPaymentAccount_IsStillIncluded()
    {
        await CreateLoanAsync(paymentAccountId: null);

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var item = Assert.Single(AllItems(analysis));
        Assert.Equal("Loan", item.ItemType);
        Assert.Equal(1076m, analysis.TotalMonthlyAllocated);
    }

    [Theory]
    [InlineData(false, 49000, 1076)]
    [InlineData(true, 0, 1076)]
    [InlineData(true, 49000, 0)]
    public async Task UserViewsAnalysis_InactiveZeroBalanceOrZeroPaymentLoan_IsExcluded(bool isActive, double balance, double payment)
    {
        await CreateLoanAsync(balance: (decimal)balance, payment: (decimal)payment, isActive: isActive);

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        Assert.Empty(analysis.Sections);
        Assert.Equal(0m, analysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task UserViewsAnalysis_LoanMaturityBoundaries_OnlyPastMaturityIsExcluded()
    {
        var today = DateTime.UtcNow.Date;
        await CreateLoanAsync("Matured", maturityDate: today.AddDays(-1));
        await CreateLoanAsync("Matures Today", maturityDate: today);
        await CreateLoanAsync("Matures Later", maturityDate: today.AddYears(1));
        await CreateLoanAsync("No Maturity", maturityDate: null);

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var names = AllItems(analysis).Select(i => i.Name).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "Matures Later", "Matures Today", "No Maturity" }, names);
    }

    [Theory]
    [InlineData("Loan Repayment", "Loan", "Loans", "Debt", "Loan Repayment")]
    [InlineData("loan", "Loans", "Debt", null, "loan")]
    [InlineData("LOANS", "Debt", null, null, "LOANS")]
    [InlineData("Debt", null, null, null, "Debt")]
    public async Task UserViewsAnalysis_LoanCategory_FollowsNamePreference(string a, string? b, string? c, string? d, string expectedName)
    {
        foreach (var name in new[] { d, c, b, a })
        {
            if (name != null)
                await CreateCategoryAsync(name, CategoryType.Fixed);
        }
        await CreateLoanAsync();

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var group = analysis.Sections.Single().Categories.Single();
        Assert.Equal(expectedName, group.CategoryName);
    }

    [Fact]
    public async Task UserViewsAnalysis_InactiveLoanRepaymentCategory_IsSkippedForNextName()
    {
        var inactive = await CreateCategoryAsync("Loan Repayment", CategoryType.Fixed);
        inactive.IsActive = false;
        await _categoryService.UpdateCategoryAsync(inactive);
        await CreateCategoryAsync("Debt", CategoryType.Fixed);
        await CreateLoanAsync();

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        Assert.Equal("Debt", analysis.Sections.Single().Categories.Single().CategoryName);
    }

    [Fact]
    public async Task UserViewsAnalysis_NoLoanCategory_UsesSyntheticFixedLoanRepayment()
    {
        await CreateCategoryAsync("Housing", CategoryType.Fixed);
        await CreateLoanAsync();

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var section = analysis.Sections.Single(s => s.Type == CategoryType.Fixed);
        var group = Assert.Single(section.Categories);
        Assert.Equal(0, group.CategoryId);
        Assert.Equal("Loan Repayment", group.CategoryName);
        Assert.Equal(1076m, group.CategoryTotal);
    }

    [Fact]
    public async Task UserViewsAnalysis_TransferIntoActiveLoan_IsNotDoubleCounted()
    {
        var checking = await CreateAccountAsync();
        var savings = await CreateAccountAsync("Savings");
        var loanCategory = await CreateCategoryAsync("Loan Repayment", CategoryType.Fixed);
        var transferCategory = await CreateCategoryAsync("Savings Transfer", CategoryType.Savings);
        var loan = await CreateLoanAsync(paymentAccountId: checking.Id);
        await CreateTransferAsync(loanCategory.Id, checking.Id, loan.Id, "Pay SoFi", 1076m);
        await CreateTransferAsync(transferCategory.Id, checking.Id, savings.Id, "Save", 200m);

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var items = AllItems(analysis);
        Assert.DoesNotContain(items, i => i.Name == "Pay SoFi");
        Assert.Contains(items, i => i.Name == "Save");
        Assert.Equal(1276m, analysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task UserViewsAnalysis_TransferIntoExcludedLoan_StillCounts()
    {
        var checking = await CreateAccountAsync();
        var category = await CreateCategoryAsync("Loan Repayment", CategoryType.Fixed);
        var paidOff = await CreateLoanAsync("Paid Off", balance: 0m);
        await CreateTransferAsync(category.Id, checking.Id, paidOff.Id, "Final payment", 300m);

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        Assert.Contains(AllItems(analysis), i => i.Name == "Final payment");
    }

    [Fact]
    public async Task UserViewsAnalysis_PlanOverridesLoanPayment_PlanAndRealDiffer()
    {
        await CreateLoanAsync();
        var plan = await CreatePlanAsync();

        SwitchToPlan(plan.Id);
        var planLoan = (await _accountService.GetAllAccountsAsync()).OfType<LoanAccount>().Single();
        planLoan.MonthlyPayment = 1500m;
        await _accountService.UpdateAccountAsync(planLoan);

        var planAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        Assert.Equal(1500m, planAnalysis.TotalMonthlyAllocated);

        SwitchToPlan(null);
        var realAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        Assert.Equal(1076m, realAnalysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task UserViewsAnalysis_PlanDeactivatesLoan_PlanExcludesItAndRealKeepsIt()
    {
        await CreateLoanAsync();
        var plan = await CreatePlanAsync();

        SwitchToPlan(plan.Id);
        var planLoan = (await _accountService.GetAllAccountsAsync()).OfType<LoanAccount>().Single();
        planLoan.IsActive = false;
        await _accountService.UpdateAccountAsync(planLoan);

        Assert.Empty((await _analysisService.GetBudgetAnalysisAsync()).Sections);

        SwitchToPlan(null);
        Assert.Equal(1076m, (await _analysisService.GetBudgetAnalysisAsync()).TotalMonthlyAllocated);
    }

    [Fact]
    public async Task UserViewsAnalysis_PlanOnlyLoan_AppearsOnlyInThatPlan()
    {
        var plan = await CreatePlanAsync();

        SwitchToPlan(plan.Id);
        await CreateLoanAsync("Plan Loan", payment: 400m);

        var planAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        Assert.Contains(AllItems(planAnalysis), i => i.Name == "Plan Loan");
        Assert.Equal(400m, planAnalysis.TotalMonthlyAllocated);

        SwitchToPlan(null);
        var realAnalysis = await _analysisService.GetBudgetAnalysisAsync();
        Assert.Empty(realAnalysis.Sections);
    }

    [Fact]
    public async Task UserViewsAnalysis_ItemsPastEndDate_AreExcludedUntilTheEndDateHasPassed()
    {
        var today = DateTime.UtcNow.Date;
        var account = await CreateAccountAsync();
        var fixedCat = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        var incomeCat = await CreateCategoryAsync("Salary", CategoryType.Income);

        async Task AddExpense(string name, DateTime? end)
        {
            await _unitOfWork.Expenses.AddAsync(new Expense
            {
                Name = name, Amount = 10m, CategoryId = fixedCat.Id, PaymentAccountId = account.Id,
                StartDate = today.AddYears(-1), EndDate = end, Frequency = "Monthly", IsActive = true
            });
            await _unitOfWork.SaveChangesAsync();
        }

        async Task AddIncome(string name, DateTime? end)
        {
            await _unitOfWork.Incomes.AddAsync(new Income
            {
                Name = name, Amount = 100m, CategoryId = incomeCat.Id, DepositAccountId = account.Id,
                StartDate = today.AddYears(-1), EndDate = end, Frequency = "Monthly", IsActive = true
            });
            await _unitOfWork.SaveChangesAsync();
        }

        async Task AddTransfer(string name, DateTime? end)
        {
            await _unitOfWork.Transfers.AddAsync(new Transfer
            {
                Name = name, Amount = 20m, CategoryId = fixedCat.Id, FromAccountId = account.Id,
                StartDate = today.AddYears(-1), EndDate = end, Frequency = "Monthly", IsActive = true
            });
            await _unitOfWork.SaveChangesAsync();
        }

        await AddExpense("Expense Yesterday", today.AddDays(-1));
        await AddExpense("Expense Today", today);
        await AddExpense("Expense Future", today.AddDays(30));
        await AddExpense("Expense Open", null);
        await AddIncome("Income Yesterday", today.AddDays(-1));
        await AddIncome("Income Today", today);
        await AddIncome("Income Open", null);
        await AddTransfer("Transfer Yesterday", today.AddDays(-1));
        await AddTransfer("Transfer Today", today);
        await AddTransfer("Transfer Future", today.AddDays(30));

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        var names = AllItems(analysis).Select(i => i.Name).OrderBy(n => n).ToList();
        Assert.Equal(new[]
        {
            "Expense Future", "Expense Open", "Expense Today",
            "Income Open", "Income Today",
            "Transfer Future", "Transfer Today"
        }, names);
        Assert.Equal(200m, analysis.TotalMonthlyIncome);
    }

    [Fact]
    public async Task UserViewsAnalysis_DynamicCardPayment_UsesNextProjectedAmount_NotStoredZero()
    {
        var checking = await CreateAccountAsync("Checking", 8000m);
        var card = (CreditCardAccount)await _accountService.CreateAccountAsync(new CreditCardAccount
        {
            Name = "Visa",
            CreditLimit = 8000m,
            CurrentBalance = 2460m,
            StatementBalance = 2100m,
            Balance = 5540m,
            StatementDay = 20,
            PaymentDate = 15
        });
        var exempt = await CreateCategoryAsync("Card Payment", CategoryType.Exempt);
        var transfer = new Transfer
        {
            Name = "Apple Payment",
            Amount = 0m,
            CategoryId = exempt.Id,
            FromAccountId = checking.Id,
            ToAccountId = card.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(6),
            Frequency = "Monthly",
            IsActive = true,
            UseDynamicAmount = true,
            DynamicAmountType = "StatementBalance"
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();

        var analysis = await _analysisService.GetBudgetAnalysisAsync();
        var item = analysis.Sections.SelectMany(s => s.Categories).SelectMany(c => c.Items)
            .Single(i => i.Name == "Apple Payment");

        Assert.True(item.UseDynamicAmount);
        Assert.Equal(2100m, item.ResolvedNextAmount);
        Assert.Equal(2100m, item.MonthlyAmount);
        Assert.Equal(2100m, item.OriginalAmount);
        Assert.Equal("Statement balance", item.DynamicAmountLabel);
        Assert.NotNull(item.ResolvedNextDate);
        Assert.Equal(0m, analysis.TotalMonthlyAllocated);
        var exemptSection = analysis.Sections.Single(s => s.Type == CategoryType.Exempt);
        Assert.Equal(2100m, exemptSection.SectionTotal);
    }

    [Fact]
    public async Task UserViewsAnalysis_UnresolvableDynamicTransfer_KeepsLabelAndDoesNotInventAnAmount()
    {
        var checking = await CreateAccountAsync();
        var other = await CreateAccountAsync("Other", 100m);
        var category = await CreateCategoryAsync("Moves", CategoryType.Fixed);
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Broken dynamic",
            Amount = 0m,
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = other.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(3),
            Frequency = "Monthly",
            IsActive = true,
            UseDynamicAmount = true,
            DynamicAmountType = "CurrentBalance"
        });
        await _unitOfWork.SaveChangesAsync();

        var analysis = await _analysisService.GetBudgetAnalysisAsync();
        var item = analysis.Sections.SelectMany(s => s.Categories).SelectMany(c => c.Items)
            .Single(i => i.Name == "Broken dynamic");

        Assert.True(item.UseDynamicAmount);
        Assert.Null(item.ResolvedNextAmount);
        Assert.Equal("Current balance", item.DynamicAmountLabel);
        Assert.Equal(0m, item.MonthlyAmount);
    }

    [Fact]
    public async Task UserViewsAnalysis_FutureStartAndOneTimeItems_AreStillIncluded()
    {
        var account = await CreateAccountAsync();
        var fixedCat = await CreateCategoryAsync("Housing", CategoryType.Fixed);
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Starts Next Month", Amount = 50m, CategoryId = fixedCat.Id, PaymentAccountId = account.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(40), Frequency = "Monthly", IsActive = true
        });
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "One Time", Amount = 75m, CategoryId = fixedCat.Id, PaymentAccountId = account.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = string.Empty, IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        var analysis = await _analysisService.GetBudgetAnalysisAsync();

        Assert.Equal(125m, analysis.TotalMonthlyAllocated);
    }

    #endregion
}
