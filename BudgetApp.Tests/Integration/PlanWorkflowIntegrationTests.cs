using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Integration;

/// <summary>
/// Integration tests for Budget Plans end-to-end user workflows.
/// Validates that plan isolation works correctly: items created/edited in plan mode
/// don't bleed into the real budget, and applying a plan correctly promotes plan data.
/// </summary>
public class PlanWorkflowIntegrationTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly BudgetPlanService _planService;

    public PlanWorkflowIntegrationTests()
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

    #region Context Switching Helpers

    /// <summary>
    /// Switches to real budget context (BudgetPlanId == null) and returns services scoped to real budget.
    /// </summary>
    private (ExpenseService expenses, IncomeService incomes, TransferService transfers, CategoryService categories, AccountService accounts) SwitchToRealBudget()
    {
        _context.SetPlanContext(null);
        var planCtx = new PlanContextService(); // ActivePlanId = null
        return (
            new ExpenseService(_unitOfWork, planCtx, new PlanOverlayService()),
            new IncomeService(_unitOfWork, planCtx, new PlanOverlayService()),
            new TransferService(_unitOfWork, planCtx, new PlanOverlayService()),
            new CategoryService(_unitOfWork, planCtx),
            new AccountService(_unitOfWork, planCtx, new PlanOverlayService())
        );
    }

    /// <summary>
    /// Switches to plan context and returns services scoped to that plan.
    /// All entities created via the returned services will have BudgetPlanId set.
    /// </summary>
    private (ExpenseService expenses, IncomeService incomes, TransferService transfers, CategoryService categories, AccountService accounts) SwitchToPlan(int planId, string planName)
    {
        _context.SetPlanContext(planId);
        var planCtx = new PlanContextService();
        planCtx.SetActivePlan(planId, planName);
        return (
            new ExpenseService(_unitOfWork, planCtx, new PlanOverlayService()),
            new IncomeService(_unitOfWork, planCtx, new PlanOverlayService()),
            new TransferService(_unitOfWork, planCtx, new PlanOverlayService()),
            new CategoryService(_unitOfWork, planCtx),
            new AccountService(_unitOfWork, planCtx, new PlanOverlayService())
        );
    }

    #endregion

    #region Plan Isolation — Expense CRUD

    [Fact]
    public async Task UserCreatesExpenseInPlanMode_ExpenseIsIsolatedFromRealBudget()
    {
        // Arrange - Real budget has "Rent $1500"
        var (realExpenses, _, _, realCategories, _) = SwitchToRealBudget();
        var category = await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#000000"
        });
        await realExpenses.CreateExpenseAsync(new Expense
        {
            Name = "Rent", Amount = 1500m, CategoryId = category.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true
        });

        // Create plan (copies "Rent" to plan)
        var plan = await _planService.CreatePlanAsync("Moving Plan");

        // Switch to plan context and create a NEW expense that only exists in the plan
        var (planExpenses, _, _, planCategories, _) = SwitchToPlan(plan.Id, plan.Name);
        var planCategory = (await _unitOfWork.Categories.GetAllAsync()).First();
        await planExpenses.CreateExpenseAsync(new Expense
        {
            Name = "New Gym", Amount = 50m, CategoryId = planCategory.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true
        });

        // Switch back to real budget and verify "New Gym" is NOT visible
        (realExpenses, _, _, _, _) = SwitchToRealBudget();
        var realBudgetExpenses = (await realExpenses.GetAllExpensesAsync()).ToList();
        Assert.DoesNotContain(realBudgetExpenses, e => e.Name == "New Gym");
        Assert.Contains(realBudgetExpenses, e => e.Name == "Rent");

        // Switch to plan and verify "New Gym" IS visible (along with copied "Rent")
        (planExpenses, _, _, _, _) = SwitchToPlan(plan.Id, plan.Name);
        var planBudgetExpenses = (await planExpenses.GetAllExpensesAsync()).ToList();
        Assert.Contains(planBudgetExpenses, e => e.Name == "New Gym");
        Assert.Contains(planBudgetExpenses, e => e.Name == "Rent");
    }

    [Fact]
    public async Task UserDeletesExpenseInPlanMode_RealBudgetExpenseUnaffected()
    {
        // Arrange - Real budget has "Rent $1500"
        var (realExpenses, _, _, realCategories, _) = SwitchToRealBudget();
        var category = await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#000000"
        });
        await realExpenses.CreateExpenseAsync(new Expense
        {
            Name = "Rent", Amount = 1500m, CategoryId = category.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true
        });

        // Create plan (copies "Rent" to plan)
        var plan = await _planService.CreatePlanAsync("Delete Test Plan");

        // Switch to plan context and delete the plan's copy of "Rent"
        var (planExpenses, _, _, _, _) = SwitchToPlan(plan.Id, plan.Name);
        var planRent = (await planExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        await planExpenses.DeleteExpenseAsync(planRent.Id);

        // Switch back to real budget and verify original "Rent" still exists
        (realExpenses, _, _, _, _) = SwitchToRealBudget();
        var realBudgetExpenses = (await realExpenses.GetAllExpensesAsync()).ToList();
        Assert.Single(realBudgetExpenses);
        Assert.Equal("Rent", realBudgetExpenses[0].Name);
        Assert.Equal(1500m, realBudgetExpenses[0].Amount);
    }

    [Fact]
    public async Task UserModifiesExpenseInPlanMode_RealBudgetUnchanged()
    {
        // Arrange - Real budget has "Rent $1500"
        var (realExpenses, _, _, realCategories, _) = SwitchToRealBudget();
        var category = await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#000000"
        });
        await realExpenses.CreateExpenseAsync(new Expense
        {
            Name = "Rent", Amount = 1500m, CategoryId = category.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true
        });

        // Create plan (copies "Rent" to plan)
        var plan = await _planService.CreatePlanAsync("Rent Increase Plan");

        // Switch to plan context, update "Rent" to $2000 (simulating "what if rent goes up")
        var (planExpenses, _, _, _, _) = SwitchToPlan(plan.Id, plan.Name);
        var planRent = (await planExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        planRent.Amount = 2000m;
        await planExpenses.UpdateExpenseAsync(planRent);

        // Switch to real budget — verify original "Rent" is still $1500
        (realExpenses, _, _, _, _) = SwitchToRealBudget();
        var realRent = (await realExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        Assert.Equal(1500m, realRent.Amount);

        // Switch back to plan — verify plan "Rent" is $2000
        (planExpenses, _, _, _, _) = SwitchToPlan(plan.Id, plan.Name);
        var updatedPlanRent = (await planExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        Assert.Equal(2000m, updatedPlanRent.Amount);
    }

    #endregion

    #region Apply Plan Workflow

    [Fact]
    public async Task UserAppliesPlan_WithModifiedExpenses_ChangesPropagate()
    {
        // Arrange - Real budget has "Rent $1500"
        var (realExpenses, _, _, realCategories, _) = SwitchToRealBudget();
        var category = await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#000000"
        });
        await realExpenses.CreateExpenseAsync(new Expense
        {
            Name = "Rent", Amount = 1500m, CategoryId = category.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true
        });

        // Create plan and update "Rent" to $2000 in the plan (creates an override)
        var plan = await _planService.CreatePlanAsync("Moving Plan");
        var (planExpenses, _, _, _, _) = SwitchToPlan(plan.Id, plan.Name);
        var planRent = (await planExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        planRent.Amount = 2000m;
        await planExpenses.UpdateExpenseAsync(planRent);

        // Apply the plan — overrides flow into real, plan is deleted (no archive in overlay model)
        SwitchToRealBudget();
        await _planService.ApplyPlanAsync(plan.Id);

        // Assert - Real budget "Rent" is now $2000
        (realExpenses, _, _, _, _) = SwitchToRealBudget();
        var finalRealExpenses = (await realExpenses.GetAllExpensesAsync()).ToList();
        Assert.Single(finalRealExpenses);
        Assert.Equal("Rent", finalRealExpenses[0].Name);
        Assert.Equal(2000m, finalRealExpenses[0].Amount);

        // Plan is deleted; no archive plan is created under the overlay model
        var allPlans = (await _planService.GetAllPlansAsync()).ToList();
        Assert.Empty(allPlans);
    }

    #endregion

    #region Multi-Plan Isolation

    [Fact]
    public async Task TwoPlansAreIndependent_ModifyingOneDoesNotAffectOther()
    {
        // Arrange - Real budget has "Rent $1500"
        var (realExpenses, _, _, realCategories, _) = SwitchToRealBudget();
        var category = await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#000000"
        });
        await realExpenses.CreateExpenseAsync(new Expense
        {
            Name = "Rent", Amount = 1500m, CategoryId = category.Id,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true
        });

        // Create Plan A and Plan B
        var planA = await _planService.CreatePlanAsync("Plan A");
        var planB = await _planService.CreatePlanAsync("Plan B");

        // Switch to Plan A and update "Rent" to $2000
        var (planAExpenses, _, _, _, _) = SwitchToPlan(planA.Id, planA.Name);
        var planARent = (await planAExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        planARent.Amount = 2000m;
        await planAExpenses.UpdateExpenseAsync(planARent);

        // Switch to Plan B and verify "Rent" is still $1500 (not affected by Plan A changes)
        var (planBExpenses, _, _, _, _) = SwitchToPlan(planB.Id, planB.Name);
        var planBRent = (await planBExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        Assert.Equal(1500m, planBRent.Amount);
    }

    #endregion

    #region Category Isolation

    [Fact]
    public async Task UserAddsCategoryInPlanMode_CategoryIsSharedAcrossRealAndAllPlans()
    {
        // Categories are reference data shared globally — creating one in plan context still tags it to real.
        var (_, _, _, realCategories, _) = SwitchToRealBudget();
        await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#0000FF"
        });

        var plan = await _planService.CreatePlanAsync("Moving Plan");

        var (_, _, _, planCategories, _) = SwitchToPlan(plan.Id, plan.Name);
        await planCategories.CreateCategoryAsync(new Category
        {
            Name = "Moving Costs", Type = CategoryType.Flexible, Color = "#FF0000"
        });

        // Real budget sees the new category — it was added globally, not plan-scoped
        (_, _, _, realCategories, _) = SwitchToRealBudget();
        var realBudgetCategories = (await realCategories.GetAllCategoriesAsync()).ToList();
        Assert.Contains(realBudgetCategories, c => c.Name == "Moving Costs");
        Assert.Contains(realBudgetCategories, c => c.Name == "Housing");

        // Plan context sees both
        (_, _, _, planCategories, _) = SwitchToPlan(plan.Id, plan.Name);
        var planBudgetCategories = (await planCategories.GetAllCategoriesAsync()).ToList();
        Assert.Contains(planBudgetCategories, c => c.Name == "Moving Costs");
        Assert.Contains(planBudgetCategories, c => c.Name == "Housing");

        // The category was tagged to real, not the plan
        var planTagged = await _unitOfWork.Categories.FindUnfilteredAsync(c => c.BudgetPlanId == plan.Id);
        Assert.Empty(planTagged);
    }

    #endregion

    #region Projection Isolation

    [Fact]
    public async Task UserViewsProjection_InPlanMode_AppliesOverrides()
    {
        // Arrange - Real budget has expense "Rent $1500/month" and a checking account
        var (realExpenses, _, _, realCategories, realAccounts) = SwitchToRealBudget();
        var category = await realCategories.CreateCategoryAsync(new Category
        {
            Name = "Housing", Type = CategoryType.Fixed, Color = "#000000"
        });
        var account = await realAccounts.CreateAccountAsync(new CheckingAccount
        {
            Name = "Checking", Balance = 5000m
        });
        await realExpenses.CreateExpenseAsync(new Expense
        {
            Name = "Rent", Amount = 1500m, CategoryId = category.Id,
            PaymentAccountId = account.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(-1),
            Frequency = "Monthly", IsActive = true
        });

        // Create plan and update "Rent" to $2000 in the plan (creates override on real expense)
        var plan = await _planService.CreatePlanAsync("What-If Plan");
        var (planExpenses, _, _, _, _) = SwitchToPlan(plan.Id, plan.Name);
        var planRent = (await planExpenses.GetAllExpensesAsync()).First(e => e.Name == "Rent");
        planRent.Amount = 2000m;
        await planExpenses.UpdateExpenseAsync(planRent);

        // Projection in real budget context uses $1500
        var realProjectionService = new ProjectionService(_unitOfWork, new PlanContextService());
        SwitchToRealBudget();
        var realProjectedBalance = await realProjectionService.GetProjectedBalanceAsync(account.Id, DateTime.UtcNow.AddDays(40));

        // Projection in plan context uses $2000 (lower balance due to higher rent).
        // Same real account.Id — the plan inherits it, override applies the rent diff.
        var planCtx = new PlanContextService();
        planCtx.SetActivePlan(plan.Id, plan.Name);
        var planProjectionService = new ProjectionService(_unitOfWork, planCtx);
        _context.SetPlanContext(plan.Id);
        var planProjectedBalance = await planProjectionService.GetProjectedBalanceAsync(account.Id, DateTime.UtcNow.AddDays(40));

        Assert.True(planProjectedBalance < realProjectedBalance,
            $"Plan projection ({planProjectedBalance}) should be lower than real budget projection ({realProjectedBalance}) due to higher rent");
    }

    #endregion

    #region Name Validation

    [Fact]
    public async Task UserCreatesplanWithEmptyName_ShouldReceiveError()
    {
        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.CreatePlanAsync(""));
        Assert.Contains("empty", ex.Message);
    }

    [Fact]
    public async Task UserCreatesPlanWithDuplicateName_ShouldReceiveError()
    {
        // Arrange
        await _planService.CreatePlanAsync("Moving Scenario");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planService.CreatePlanAsync("Moving Scenario"));
        Assert.Contains("already exists", ex.Message);
    }

    #endregion
}
