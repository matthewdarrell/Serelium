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
/// Tests for BudgetPlanService under the diff/overlay model.
/// Plans no longer deep-copy real budget data; they store override rows and plan-only entities.
/// </summary>
public class BudgetPlanServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly BudgetPlanService _planService;

    public BudgetPlanServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _planService = new BudgetPlanService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    // ---- Helpers ----

    private async Task<Category> CreateRealCategoryAsync(string name = "Test")
    {
        var category = new Category { Name = name, Type = CategoryType.Fixed, Color = "#000", IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();
        return category;
    }

    private async Task<Expense> CreateRealExpenseAsync(int categoryId, string name = "Rent", decimal amount = 1500m)
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            StartDate = DateTime.UtcNow.Date,
            Frequency = "Monthly",
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
        return expense;
    }

    // ---- CreatePlanAsync ----

    [Fact]
    public async Task UserCreatesPlan_WithValidName_ShouldSucceed()
    {
        var plan = await _planService.CreatePlanAsync("Test Plan", "A test plan");

        Assert.True(plan.Id > 0);
        Assert.Equal("Test Plan", plan.Name);
        Assert.Equal("A test plan", plan.Description);
        Assert.True(plan.IsActive);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldNotCopyRealBudgetData()
    {
        // Under the overlay model, creating a plan inserts only the BudgetPlan row.
        // Real entities stay tagged to real budget; plan inherits them via the query filter.
        var category = await CreateRealCategoryAsync("Housing");
        await CreateRealExpenseAsync(category.Id, "Rent", 1500m);

        var plan = await _planService.CreatePlanAsync("My Plan");

        var planTaggedExpenses = (await _unitOfWork.Expenses
            .FindUnfilteredAsync(e => e.BudgetPlanId == plan.Id)).ToList();
        var planTaggedCategories = (await _unitOfWork.Categories
            .FindUnfilteredAsync(c => c.BudgetPlanId == plan.Id)).ToList();
        Assert.Empty(planTaggedExpenses);
        Assert.Empty(planTaggedCategories);

        // Real budget is unchanged
        var realExpenses = (await _unitOfWork.Expenses
            .FindUnfilteredAsync(e => e.BudgetPlanId == null)).ToList();
        Assert.Single(realExpenses);
        Assert.Equal("Rent", realExpenses[0].Name);
    }

    [Fact]
    public async Task UserCreatesPlan_WithDuplicateName_ShouldThrow()
    {
        await _planService.CreatePlanAsync("Existing");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.CreatePlanAsync("Existing"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UserCreatesPlan_WithEmptyName_ShouldThrow()
    {
        var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.CreatePlanAsync(""));
        Assert.Contains("empty", ex1.Message);

        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.CreatePlanAsync("   "));
        Assert.Contains("empty", ex2.Message);
    }

    [Fact]
    public async Task UserCreatesPlan_ShouldNotModifyRealBudget()
    {
        var category = await CreateRealCategoryAsync("Housing");
        var realExpense = await CreateRealExpenseAsync(category.Id, "Rent", 1500m);

        await _planService.CreatePlanAsync("Plan");

        var stillReal = (await _unitOfWork.Expenses
            .FindUnfilteredAsync(e => e.Id == realExpense.Id)).First();
        Assert.Null(stillReal.BudgetPlanId);
        Assert.Equal(1500m, stillReal.Amount);
    }

    // ---- GetAllPlansAsync / GetPlanAsync ----

    [Fact]
    public async Task UserViewsAllPlans_ShouldReturnActivePlans()
    {
        await _planService.CreatePlanAsync("Plan 1");
        await _planService.CreatePlanAsync("Plan 2");

        var plans = (await _planService.GetAllPlansAsync()).ToList();
        Assert.Equal(2, plans.Count);
    }

    [Fact]
    public async Task UserViewsAllPlans_WithNoPlans_ShouldReturnEmpty()
    {
        var plans = await _planService.GetAllPlansAsync();
        Assert.Empty(plans);
    }

    [Fact]
    public async Task UserGetsPlan_WithValidId_ShouldReturnPlan()
    {
        var created = await _planService.CreatePlanAsync("My Plan");

        var fetched = await _planService.GetPlanAsync(created.Id);
        Assert.NotNull(fetched);
        Assert.Equal("My Plan", fetched.Name);
    }

    [Fact]
    public async Task UserGetsPlan_WithInvalidId_ShouldReturnNull()
    {
        var result = await _planService.GetPlanAsync(99999);
        Assert.Null(result);
    }

    // ---- DeletePlanAsync ----

    [Fact]
    public async Task UserDeletesPlan_ShouldRemovePlan()
    {
        var plan = await _planService.CreatePlanAsync("To Delete");

        await _planService.DeletePlanAsync(plan.Id);

        var fetched = await _planService.GetPlanAsync(plan.Id);
        Assert.Null(fetched);
    }

    [Fact]
    public async Task UserDeletesPlan_WithInvalidId_ShouldThrow()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.DeletePlanAsync(99999));
        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public async Task UserDeletesPlan_ShouldCascadeDeleteOverridesAndPlanOnlyEntities()
    {
        var category = await CreateRealCategoryAsync();
        var realExpense = await CreateRealExpenseAsync(category.Id);

        var plan = await _planService.CreatePlanAsync("Cascade Test");

        await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
        {
            BudgetPlanId = plan.Id,
            ExpenseId = realExpense.Id,
            Amount = 2000m,
            OverriddenFields = "Amount",
            CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Plan-only Expense",
            Amount = 100m,
            CategoryId = category.Id,
            Frequency = "Monthly",
            StartDate = DateTime.UtcNow.Date,
            BudgetPlanId = plan.Id,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.DeletePlanAsync(plan.Id);

        var remainingOverrides = await _unitOfWork.ExpenseOverrides
            .FindUnfilteredAsync(o => o.BudgetPlanId == plan.Id);
        var remainingPlanExpenses = await _unitOfWork.Expenses
            .FindUnfilteredAsync(e => e.BudgetPlanId == plan.Id);
        Assert.Empty(remainingOverrides);
        Assert.Empty(remainingPlanExpenses);

        // Real expense survives
        var realStillThere = await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == realExpense.Id);
        Assert.Single(realStillThere);
    }

    // ---- RenamePlanAsync ----

    [Fact]
    public async Task UserRenamesPlan_WithValidName_ShouldSucceed()
    {
        var plan = await _planService.CreatePlanAsync("Original");

        var renamed = await _planService.RenamePlanAsync(plan.Id, "Renamed");
        Assert.Equal("Renamed", renamed.Name);
    }

    [Fact]
    public async Task UserRenamesPlan_WithDuplicateName_ShouldThrow()
    {
        await _planService.CreatePlanAsync("Existing");
        var plan = await _planService.CreatePlanAsync("Plan");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.RenamePlanAsync(plan.Id, "Existing"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UserRenamesPlan_WithSameName_ShouldSucceed()
    {
        var plan = await _planService.CreatePlanAsync("Plan");
        var renamed = await _planService.RenamePlanAsync(plan.Id, "Plan");
        Assert.Equal("Plan", renamed.Name);
    }

    [Fact]
    public async Task UserRenamesPlan_WithInvalidId_ShouldThrow()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.RenamePlanAsync(99999, "X"));
        Assert.Contains("not found", ex.Message);
    }

    // ---- ApplyPlanAsync ----

    [Fact]
    public async Task UserAppliesPlan_WithExpenseOverride_AppliesToRealEntity()
    {
        var category = await CreateRealCategoryAsync();
        var realExpense = await CreateRealExpenseAsync(category.Id, "Rent", 1500m);
        var plan = await _planService.CreatePlanAsync("Apply Test");

        // Add an override that bumps Rent to $2000 in the plan
        await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
        {
            BudgetPlanId = plan.Id,
            ExpenseId = realExpense.Id,
            Amount = 2000m,
            OverriddenFields = "Amount",
            CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.ApplyPlanAsync(plan.Id);

        // Real expense now has the override's value
        var updated = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == realExpense.Id)).First();
        Assert.Equal(2000m, updated.Amount);
        Assert.Equal("Rent", updated.Name); // not overridden

        // Plan is gone
        Assert.Null(await _planService.GetPlanAsync(plan.Id));
    }

    [Fact]
    public async Task UserAppliesPlan_WithTombstone_HardDeletesRealEntity()
    {
        var category = await CreateRealCategoryAsync();
        var realExpense = await CreateRealExpenseAsync(category.Id);
        var plan = await _planService.CreatePlanAsync("Tombstone Test");

        await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
        {
            BudgetPlanId = plan.Id,
            ExpenseId = realExpense.Id,
            IsTombstone = true,
            OverriddenFields = string.Empty,
            CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.ApplyPlanAsync(plan.Id);

        var remaining = await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == realExpense.Id);
        Assert.Empty(remaining);
    }

    [Fact]
    public async Task UserAppliesPlan_WithPlanOnlyExpense_PromotesToReal()
    {
        var category = await CreateRealCategoryAsync();
        var plan = await _planService.CreatePlanAsync("Promote Test");

        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Plan-only Subscription",
            Amount = 50m,
            CategoryId = category.Id,
            Frequency = "Monthly",
            StartDate = DateTime.UtcNow.Date,
            IsActive = true,
            BudgetPlanId = plan.Id
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.ApplyPlanAsync(plan.Id);

        var realExpenses = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.BudgetPlanId == null)).ToList();
        Assert.Contains(realExpenses, e => e.Name == "Plan-only Subscription" && e.Amount == 50m);
    }

    [Fact]
    public async Task UserAppliesPlan_WithMultipleEntityTypes_AppliesAllAndDeletesPlan()
    {
        var category = await CreateRealCategoryAsync();
        var realExpense = await CreateRealExpenseAsync(category.Id);

        var realIncome = new Income { Name = "Salary", Amount = 5000m, CategoryId = category.Id,
            Frequency = "Monthly", StartDate = DateTime.UtcNow.Date, IsActive = true };
        await _unitOfWork.Incomes.AddAsync(realIncome);

        var realCheckingAccount = new CheckingAccount { Name = "Chase", Balance = 1000m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(realCheckingAccount);
        await _unitOfWork.SaveChangesAsync();

        var plan = await _planService.CreatePlanAsync("Multi Test");

        await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
        {
            BudgetPlanId = plan.Id, ExpenseId = realExpense.Id, Amount = 2000m,
            OverriddenFields = "Amount", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.IncomeOverrides.AddAsync(new IncomeOverride
        {
            BudgetPlanId = plan.Id, IncomeId = realIncome.Id, Amount = 6000m,
            OverriddenFields = "Amount", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.AccountOverrides.AddAsync(new AccountOverride
        {
            BudgetPlanId = plan.Id, AccountId = realCheckingAccount.Id, Balance = 2500m,
            OverriddenFields = "Balance", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.ApplyPlanAsync(plan.Id);

        var updatedExpense = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == realExpense.Id)).First();
        var updatedIncome = (await _unitOfWork.Incomes.FindUnfilteredAsync(i => i.Id == realIncome.Id)).First();
        var updatedAccount = (await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.Id == realCheckingAccount.Id)).First();
        Assert.Equal(2000m, updatedExpense.Amount);
        Assert.Equal(6000m, updatedIncome.Amount);
        Assert.Equal(2500m, updatedAccount.Balance);

        Assert.Null(await _planService.GetPlanAsync(plan.Id));
    }

    [Fact]
    public async Task UserAppliesPlan_WithInterestOverrides_WritesThemToRealAccounts()
    {
        var savings = new SavingsAccount { Name = "HYSA", Balance = 1000m, IsActive = true };
        var card = new CreditCardAccount { Name = "Visa", CurrentBalance = 500m, CreditLimit = 5000m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(savings);
        await _unitOfWork.Accounts.AddAsync(card);
        await _unitOfWork.SaveChangesAsync();

        var plan = await _planService.CreatePlanAsync("Interest");
        await _unitOfWork.AccountOverrides.AddAsync(new AccountOverride
        {
            BudgetPlanId = plan.Id, AccountId = savings.Id, Apy = 4.1m, InterestPostingDay = 15,
            OverriddenFields = "Apy,InterestPostingDay", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.AccountOverrides.AddAsync(new AccountOverride
        {
            BudgetPlanId = plan.Id, AccountId = card.Id, AccruesInterest = true, Apr = 22.5m, InterestPostingDay = 3,
            PromoAprEndDate = new DateTime(2027, 6, 30, 0, 0, 0, DateTimeKind.Utc),
            OverriddenFields = "AccruesInterest,Apr,InterestPostingDay,PromoAprEndDate", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.ApplyPlanAsync(plan.Id);

        var realSavings = (SavingsAccount)(await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.Id == savings.Id)).First();
        var realCard = (CreditCardAccount)(await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.Id == card.Id)).First();
        Assert.Equal(4.1m, realSavings.Apy);
        Assert.Equal(15, realSavings.InterestPostingDay);
        Assert.True(realCard.AccruesInterest);
        Assert.Equal(22.5m, realCard.Apr);
        Assert.Equal(3, realCard.InterestPostingDay);
        Assert.Equal(new DateTime(2027, 6, 30), realCard.PromoAprEndDate);
    }

    [Fact]
    public async Task UserClonesPlan_KeepsInterestOverrides()
    {
        var savings = new SavingsAccount { Name = "HYSA", Balance = 1000m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(savings);
        await _unitOfWork.SaveChangesAsync();
        var plan = await _planService.CreatePlanAsync("Source");
        await _unitOfWork.AccountOverrides.AddAsync(new AccountOverride
        {
            BudgetPlanId = plan.Id, AccountId = savings.Id, Apy = 3.3m,
            OverriddenFields = "Apy", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();

        var clone = await _planService.ClonePlanAsync(plan.Id, "Copy");

        var copied = (await _unitOfWork.AccountOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == clone.Id)).Single();
        Assert.Equal(3.3m, copied.Apy);
        Assert.Equal("Apy", copied.OverriddenFields);
    }

    [Fact]
    public async Task UserAppliesPlan_WithInvalidId_ShouldThrow()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.ApplyPlanAsync(99999));
        Assert.Contains("not found", ex.Message);
    }

    // ---- ClonePlanAsync ----

    [Fact]
    public async Task UserClonesPlan_CopiesOverridesAndPlanOnlyEntities()
    {
        var category = await CreateRealCategoryAsync();
        var realExpense = await CreateRealExpenseAsync(category.Id);
        var source = await _planService.CreatePlanAsync("Source");

        await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
        {
            BudgetPlanId = source.Id, ExpenseId = realExpense.Id, Amount = 2000m,
            OverriddenFields = "Amount", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Plan-Only Expense", Amount = 100m, CategoryId = category.Id,
            Frequency = "Monthly", StartDate = DateTime.UtcNow.Date,
            IsActive = true, BudgetPlanId = source.Id
        });
        await _unitOfWork.SaveChangesAsync();

        var clone = await _planService.ClonePlanAsync(source.Id, "Clone");

        var cloneOverrides = (await _unitOfWork.ExpenseOverrides
            .FindUnfilteredAsync(o => o.BudgetPlanId == clone.Id)).ToList();
        Assert.Single(cloneOverrides);
        Assert.Equal(realExpense.Id, cloneOverrides[0].ExpenseId);
        Assert.Equal(2000m, cloneOverrides[0].Amount);

        var clonePlanOnly = (await _unitOfWork.Expenses
            .FindUnfilteredAsync(e => e.BudgetPlanId == clone.Id)).ToList();
        Assert.Single(clonePlanOnly);
        Assert.Equal("Plan-Only Expense", clonePlanOnly[0].Name);
        Assert.NotEqual(source.Id, clone.Id);
    }

    [Fact]
    public async Task UserClonesPlan_WithPlanOnlyLoan_RemapsLoanSkipsAndLocksToTheClonedLoan()
    {
        var source = await _planService.CreatePlanAsync("Source");
        var realLoan = new LoanAccount
        {
            Name = "Real Loan", Balance = -5000m, LoanBalance = 5000m, MonthlyPayment = 200m,
            PaymentDay = 1, IsActive = true
        };
        var planLoan = new LoanAccount
        {
            Name = "Plan-Only Loan", Balance = -8000m, LoanBalance = 8000m, MonthlyPayment = 400m,
            PaymentDay = 1, IsActive = true, BudgetPlanId = source.Id
        };
        await _unitOfWork.Accounts.AddAsync(realLoan);
        await _unitOfWork.Accounts.AddAsync(planLoan);
        await _unitOfWork.SaveChangesAsync();

        var skipDate = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var (loanId, amount) in new (int, decimal?)[] { (planLoan.Id, null), (planLoan.Id, 410m), (realLoan.Id, 205m) })
        {
            await _unitOfWork.RecurringItemExceptions.AddAsync(new RecurringItemException
            {
                ItemType = "Loan", ItemId = loanId, SkipDate = skipDate.AddDays(amount.HasValue ? 31 : 0),
                AmountOverride = amount, IsActive = true, BudgetPlanId = source.Id, CreatedDate = DateTime.UtcNow
            });
        }
        await _unitOfWork.SaveChangesAsync();

        var clone = await _planService.ClonePlanAsync(source.Id, "Clone");

        var clonedLoan = Assert.Single(
            await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == clone.Id));
        Assert.NotEqual(planLoan.Id, clonedLoan.Id);
        var cloned = (await _unitOfWork.RecurringItemExceptions
            .FindUnfilteredAsync(r => r.BudgetPlanId == clone.Id)).ToList();
        Assert.Equal(3, cloned.Count);
        Assert.Equal(2, cloned.Count(r => r.ItemId == clonedLoan.Id));
        Assert.Contains(cloned, r => r.ItemId == clonedLoan.Id && r.AmountOverride == null);
        Assert.Contains(cloned, r => r.ItemId == clonedLoan.Id && r.AmountOverride == 410m);
        Assert.DoesNotContain(cloned, r => r.ItemId == planLoan.Id);
        // A skip or lock on a real loan still points at the real loan.
        Assert.Contains(cloned, r => r.ItemId == realLoan.Id && r.AmountOverride == 205m);
    }

    [Fact]
    public async Task UserClonesPlan_ShouldNotModifySourcePlan()
    {
        var category = await CreateRealCategoryAsync();
        var realExpense = await CreateRealExpenseAsync(category.Id);
        var source = await _planService.CreatePlanAsync("Source");

        await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
        {
            BudgetPlanId = source.Id, ExpenseId = realExpense.Id, Amount = 2000m,
            OverriddenFields = "Amount", CreatedDate = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();

        await _planService.ClonePlanAsync(source.Id, "Clone");

        var sourceOverrides = (await _unitOfWork.ExpenseOverrides
            .FindUnfilteredAsync(o => o.BudgetPlanId == source.Id)).ToList();
        Assert.Single(sourceOverrides);
        Assert.Equal(2000m, sourceOverrides[0].Amount);
    }

    [Fact]
    public async Task UserClonesPlan_WithDuplicateName_ShouldThrow()
    {
        var source = await _planService.CreatePlanAsync("Source");
        await _planService.CreatePlanAsync("Existing");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.ClonePlanAsync(source.Id, "Existing"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UserClonesPlan_WithEmptyName_ShouldThrow()
    {
        var source = await _planService.CreatePlanAsync("Source");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.ClonePlanAsync(source.Id, ""));
        Assert.Contains("empty", ex.Message);
    }

    [Fact]
    public async Task UserClonesPlan_WithInvalidSourceId_ShouldThrow()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.ClonePlanAsync(99999, "Clone"));
        Assert.Contains("not found", ex.Message);
    }
}
