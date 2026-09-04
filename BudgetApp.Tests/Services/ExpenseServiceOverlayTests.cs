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
/// Integration tests for ExpenseService's overlay-aware read/write routing.
/// Validates: editing a real expense in plan context creates an override (real entity untouched),
/// editing a plan-only expense mutates the row directly, deleting in plan creates a tombstone,
/// and reads return merged values.
/// </summary>
public class ExpenseServiceOverlayTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PlanOverlayService _overlay = new();

    public ExpenseServiceOverlayTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    private ExpenseService Service(int? activePlanId)
    {
        _context.SetPlanContext(activePlanId);
        var pc = new PlanContextService();
        if (activePlanId.HasValue) pc.SetActivePlan(activePlanId.Value, $"Plan {activePlanId}");
        return new ExpenseService(_unitOfWork, pc, _overlay);
    }

    private async Task<Category> CreateCategory(string name = "Cat")
    {
        var c = new Category { Name = name, Type = CategoryType.Fixed, Color = "#000", IsActive = true };
        await _unitOfWork.Categories.AddAsync(c);
        await _unitOfWork.SaveChangesAsync();
        return c;
    }

    private async Task<Expense> CreateRealExpense(int categoryId, string name = "Rent", decimal amount = 1500m)
    {
        var e = new Expense
        {
            Name = name, Amount = amount, CategoryId = categoryId,
            StartDate = DateTime.UtcNow.Date, Frequency = "Monthly", IsActive = true,
            CreatedDate = DateTime.UtcNow
        };
        await _unitOfWork.Expenses.AddAsync(e);
        await _unitOfWork.SaveChangesAsync();
        return e;
    }

    private async Task<BudgetPlan> CreatePlan()
    {
        var p = new BudgetPlan { Name = "Plan", IsActive = true, CreatedDate = DateTime.UtcNow };
        await _unitOfWork.BudgetPlans.AddAsync(p);
        await _unitOfWork.SaveChangesAsync();
        return p;
    }

    [Fact]
    public async Task UpdateRealExpenseInPlanContext_CreatesOverride_RealEntityUntouched()
    {
        var cat = await CreateCategory();
        var real = await CreateRealExpense(cat.Id, "Rent", 1500m);
        var plan = await CreatePlan();

        var inPlan = Service(plan.Id);
        var merged = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == real.Id);
        merged.Amount = 2000m;
        await inPlan.UpdateExpenseAsync(merged);

        // Real entity stays $1500
        var realDb = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == real.Id)).First();
        Assert.Equal(1500m, realDb.Amount);

        // Override row records the diff
        var overrides = (await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(overrides);
        Assert.Equal(2000m, overrides[0].Amount);
        Assert.Contains("Amount", overrides[0].OverriddenFields);

        // Plan view returns the merged value
        var rentInPlan = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == real.Id);
        Assert.Equal(2000m, rentInPlan.Amount);
    }

    [Fact]
    public async Task UpdateRealExpenseInRealContext_MutatesRealEntityDirectly()
    {
        var cat = await CreateCategory();
        var real = await CreateRealExpense(cat.Id, "Rent", 1500m);

        var inReal = Service(null);
        var fetched = (await inReal.GetAllExpensesAsync()).First(e => e.Id == real.Id);
        fetched.Amount = 1700m;
        await inReal.UpdateExpenseAsync(fetched);

        var realDb = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == real.Id)).First();
        Assert.Equal(1700m, realDb.Amount);

        // No override rows exist
        var overrides = await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => true);
        Assert.Empty(overrides);
    }

    [Fact]
    public async Task UpdatePlanOnlyExpense_MutatesRowDirectly_NoOverrideCreated()
    {
        var cat = await CreateCategory();
        var plan = await CreatePlan();

        // Create a plan-only expense
        var inPlan = Service(plan.Id);
        var planOnly = await inPlan.CreateExpenseAsync(new Expense
        {
            Name = "Plan Sub", Amount = 50m, CategoryId = cat.Id,
            Frequency = "Monthly", StartDate = DateTime.UtcNow.Date, IsActive = true
        });
        Assert.Equal(plan.Id, planOnly.BudgetPlanId);

        // Modify it
        planOnly.Amount = 75m;
        await inPlan.UpdateExpenseAsync(planOnly);

        var fromDb = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == planOnly.Id)).First();
        Assert.Equal(75m, fromDb.Amount);

        var overrides = await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => true);
        Assert.Empty(overrides);
    }

    [Fact]
    public async Task DeleteRealExpenseInPlanContext_CreatesTombstone_RealNotDeleted()
    {
        var cat = await CreateCategory();
        var real = await CreateRealExpense(cat.Id);
        var plan = await CreatePlan();

        var inPlan = Service(plan.Id);
        await inPlan.DeleteExpenseAsync(real.Id);

        var realStillThere = await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == real.Id);
        Assert.Single(realStillThere);

        var overrides = (await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(overrides);
        Assert.True(overrides[0].IsTombstone);

        // Plan view no longer shows this expense
        var inPlanList = await inPlan.GetAllExpensesAsync();
        Assert.DoesNotContain(inPlanList, e => e.Id == real.Id);
    }

    [Fact]
    public async Task DeletePlanOnlyExpense_HardDeletes()
    {
        var cat = await CreateCategory();
        var plan = await CreatePlan();
        var inPlan = Service(plan.Id);

        var planOnly = await inPlan.CreateExpenseAsync(new Expense
        {
            Name = "Plan Sub", Amount = 50m, CategoryId = cat.Id,
            Frequency = "Monthly", StartDate = DateTime.UtcNow.Date, IsActive = true
        });

        await inPlan.DeleteExpenseAsync(planOnly.Id);

        var gone = await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == planOnly.Id);
        Assert.Empty(gone);
    }

    [Fact]
    public async Task ReadInPlanContext_ReturnsRealPlusOverriddenPlusPlanOnly_ExcludesTombstones()
    {
        var cat = await CreateCategory();
        var rent = await CreateRealExpense(cat.Id, "Rent", 1500m);
        var utilities = await CreateRealExpense(cat.Id, "Utilities", 200m);
        var phone = await CreateRealExpense(cat.Id, "Phone", 80m);
        var plan = await CreatePlan();
        var inPlan = Service(plan.Id);

        // Override Rent, tombstone Phone, add plan-only Holiday
        var rentMerged = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        rentMerged.Amount = 1800m;
        await inPlan.UpdateExpenseAsync(rentMerged);

        await inPlan.DeleteExpenseAsync(phone.Id);

        await inPlan.CreateExpenseAsync(new Expense
        {
            Name = "Holiday", Amount = 500m, CategoryId = cat.Id,
            Frequency = "Yearly", StartDate = DateTime.UtcNow.Date, IsActive = true
        });

        var view = (await inPlan.GetAllExpensesAsync()).ToList();
        Assert.Equal(1800m, view.First(e => e.Name == "Rent").Amount);
        Assert.Equal(200m, view.First(e => e.Name == "Utilities").Amount);
        Assert.DoesNotContain(view, e => e.Name == "Phone");
        Assert.Contains(view, e => e.Name == "Holiday");
    }

    [Fact]
    public async Task ReadInRealContext_ReturnsOnlyRealEntities_NoOverridesApplied()
    {
        var cat = await CreateCategory();
        var rent = await CreateRealExpense(cat.Id, "Rent", 1500m);
        var plan = await CreatePlan();

        // Override Rent in the plan
        var inPlan = Service(plan.Id);
        var rentMerged = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        rentMerged.Amount = 1800m;
        await inPlan.UpdateExpenseAsync(rentMerged);

        // Real view shows $1500, not the override
        var inReal = Service(null);
        var view = (await inReal.GetAllExpensesAsync()).ToList();
        Assert.Single(view);
        Assert.Equal(1500m, view[0].Amount);
    }

    [Fact]
    public async Task RealEntityEdit_AfterPlanOverride_RealChangePropagatesIntoPlanView()
    {
        var cat = await CreateCategory();
        var rent = await CreateRealExpense(cat.Id, "Rent", 1500m);
        var plan = await CreatePlan();

        // Plan overrides only EndDate (not Amount)
        var inPlan = Service(plan.Id);
        var rentInPlan = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        rentInPlan.EndDate = new DateTime(2026, 12, 31);
        await inPlan.UpdateExpenseAsync(rentInPlan);

        // Real budget bumps the amount
        var inReal = Service(null);
        var rentInReal = (await inReal.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        rentInReal.Amount = 1800m;
        await inReal.UpdateExpenseAsync(rentInReal);

        // Switch back to plan context (re-syncs both DbContext and ExpenseService) and re-read
        inPlan = Service(plan.Id);
        var view = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        Assert.Equal(1800m, view.Amount);
        Assert.Equal(new DateTime(2026, 12, 31), view.EndDate);
    }

    [Fact]
    public async Task ResettingFieldToRealValue_RemovesFromOverriddenFields()
    {
        var cat = await CreateCategory();
        var rent = await CreateRealExpense(cat.Id, "Rent", 1500m);
        var plan = await CreatePlan();
        var inPlan = Service(plan.Id);

        // Override amount
        var rentMerged = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        rentMerged.Amount = 1800m;
        await inPlan.UpdateExpenseAsync(rentMerged);

        // Now set amount back to the real value
        var stillMerged = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == rent.Id);
        stillMerged.Amount = 1500m;
        await inPlan.UpdateExpenseAsync(stillMerged);

        // Override should still exist but no longer have Amount in OverriddenFields
        var overrides = (await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(overrides);
        Assert.DoesNotContain("Amount", overrides[0].OverriddenFields);
    }

    [Fact]
    public async Task OverrideFrequencyIntervalInPlan_AppliesAtReadTime_RealUntouched()
    {
        var cat = await CreateCategory();
        // Real expense is plain monthly (no interval)
        var real = await CreateRealExpense(cat.Id, "Autoship", 100m);
        var plan = await CreatePlan();
        var inPlan = Service(plan.Id);

        // In the plan, make it recur every 3 weeks
        var merged = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == real.Id);
        merged.Frequency = "Weekly";
        merged.FrequencyInterval = 3;
        await inPlan.UpdateExpenseAsync(merged);

        // Override records the interval
        var overrides = (await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == plan.Id)).ToList();
        Assert.Single(overrides);
        Assert.Equal(3, overrides[0].FrequencyInterval);
        Assert.Contains("FrequencyInterval", overrides[0].OverriddenFields);

        // Real budget still monthly with no interval
        var realDb = (await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.Id == real.Id)).First();
        Assert.Equal("Monthly", realDb.Frequency);
        Assert.Null(realDb.FrequencyInterval);

        // Plan view reflects the every-3-weeks cadence
        var planView = (await inPlan.GetAllExpensesAsync()).First(e => e.Id == real.Id);
        Assert.Equal("Weekly", planView.Frequency);
        Assert.Equal(3, planView.FrequencyInterval);
    }
}
