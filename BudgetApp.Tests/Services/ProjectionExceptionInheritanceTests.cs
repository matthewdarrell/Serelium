using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Verifies that per-occurrence skips and per-side amount locks (RecurringItemException) made on the
/// real budget are inherited into budget plans at projection time, while plan-created exceptions stay
/// plan-scoped and never leak back to the real budget. See "Inherit real-budget skips & locks into
/// budget plans".
/// </summary>
public class ProjectionExceptionInheritanceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PlanOverlayService _overlay = new();

    public ProjectionExceptionInheritanceTests()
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

    // Builds a ProjectionService bound to the given plan context (null = real budget). Also flips the
    // shared DbContext's query filter so reads/writes resolve against the right plan, mirroring runtime.
    private ProjectionService Projection(int? activePlanId)
    {
        _context.SetPlanContext(activePlanId);
        var pc = new PlanContextService();
        if (activePlanId.HasValue) pc.SetActivePlan(activePlanId.Value, $"Plan {activePlanId}");
        return new ProjectionService(_unitOfWork, pc, _overlay);
    }

    private async Task<Category> CreateCategory()
    {
        var c = new Category { Name = "Cat", Color = "#000", IsActive = true, CreatedDate = DateTime.UtcNow };
        await _unitOfWork.Categories.AddAsync(c);
        await _unitOfWork.SaveChangesAsync();
        return c;
    }

    private async Task<CheckingAccount> CreateChecking(string name, decimal balance)
    {
        var a = new CheckingAccount { Name = name, Balance = balance, IsActive = true, CreatedDate = DateTime.UtcNow };
        await _unitOfWork.Accounts.AddAsync(a);
        await _unitOfWork.SaveChangesAsync();
        return a;
    }

    private async Task<Expense> CreateRealExpense(int categoryId, int accountId, string name, decimal amount, DateTime start)
    {
        var e = new Expense
        {
            Name = name, Amount = amount, CategoryId = categoryId, PaymentAccountId = accountId,
            Frequency = "Monthly", StartDate = start, IsActive = true, CreatedDate = DateTime.UtcNow
        };
        await _unitOfWork.Expenses.AddAsync(e);
        await _unitOfWork.SaveChangesAsync();
        return e;
    }

    private async Task<Transfer> CreateRealTransfer(int categoryId, int fromId, int toId, string name, decimal amount, DateTime start)
    {
        var t = new Transfer
        {
            Name = name, Amount = amount, CategoryId = categoryId, FromAccountId = fromId, ToAccountId = toId,
            Frequency = "Monthly", StartDate = start, IsActive = true, CreatedDate = DateTime.UtcNow
        };
        await _unitOfWork.Transfers.AddAsync(t);
        await _unitOfWork.SaveChangesAsync();
        return t;
    }

    private async Task<BudgetPlan> CreatePlan()
    {
        var p = new BudgetPlan { Name = "What-If", IsActive = true, CreatedDate = DateTime.UtcNow };
        await _unitOfWork.BudgetPlans.AddAsync(p);
        await _unitOfWork.SaveChangesAsync();
        return p;
    }

    [Fact]
    public async Task RealBudgetSkip_IsInheritedInPlan_OccurrenceAbsent()
    {
        // Arrange — real expense, skipped on the real budget.
        var cat = await CreateCategory();
        var checking = await CreateChecking("Checking", 5000m);
        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var expense = await CreateRealExpense(cat.Id, checking.Id, "Rent", 1500m, baseDate);

        await Projection(null).SkipProjectedItemAsync("Expense", expense.Id, baseDate);
        var plan = await CreatePlan();

        // Act — view the same window inside a plan.
        var inPlan = (await Projection(plan.Id).GetAccountProjectionAsync(checking.Id, 30)).ToList();

        // Assert — the real-budget skip carries into the plan: the occurrence is gone.
        Assert.DoesNotContain(inPlan, p => p.Description == "Rent" && p.Date.Date == baseDate.Date);
    }

    [Fact]
    public async Task RealBudgetTransferLock_IsInheritedInPlan_AmountAndFlagApplied()
    {
        // Arrange — real transfer; the funding side is locked at a confirmed amount on the real budget.
        var cat = await CreateCategory();
        var checking = await CreateChecking("Checking", 5000m);
        var savings = await CreateChecking("Savings", 1000m);
        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var transfer = await CreateRealTransfer(cat.Id, checking.Id, savings.Id, "Monthly Move", 500m, baseDate);

        await Projection(null).LockProjectedAmountAsync("Transfer", transfer.Id, baseDate, checking.Id, 950m);
        var plan = await CreatePlan();

        // Act
        var inPlan = (await Projection(plan.Id).GetAccountProjectionAsync(checking.Id, 30)).ToList();

        // Assert — the locked amount (and lock flag) is honored inside the plan.
        var row = inPlan.Single(p => p.Description == "Monthly Move" && p.Date.Date == baseDate.Date);
        Assert.Equal(-950m, row.Amount);
        Assert.True(row.IsLocked);
        Assert.Equal(950m, row.LockedAmount);
    }

    [Fact]
    public async Task PlanOnlySkip_DoesNotAffectRealBudgetProjection()
    {
        // Arrange — real expense; skip it only inside the plan.
        var cat = await CreateCategory();
        var checking = await CreateChecking("Checking", 5000m);
        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var expense = await CreateRealExpense(cat.Id, checking.Id, "Gym", 50m, baseDate);
        var plan = await CreatePlan();

        await Projection(plan.Id).SkipProjectedItemAsync("Expense", expense.Id, baseDate);

        // Act — plan hides it, real budget still shows it.
        var inPlan = (await Projection(plan.Id).GetAccountProjectionAsync(checking.Id, 30)).ToList();
        var inReal = (await Projection(null).GetAccountProjectionAsync(checking.Id, 30)).ToList();

        // Assert
        Assert.DoesNotContain(inPlan, p => p.Description == "Gym" && p.Date.Date == baseDate.Date);
        Assert.Contains(inReal, p => p.Description == "Gym" && p.Date.Date == baseDate.Date);
    }

    [Fact]
    public async Task RealBudgetProjection_Unchanged_WhenPlanHasOwnException()
    {
        // Arrange — real expense; the plan adds its own skip. Real budget projection must stay intact.
        var cat = await CreateCategory();
        var checking = await CreateChecking("Checking", 5000m);
        var baseDate = DateTime.UtcNow.Date.AddDays(5);
        var expense = await CreateRealExpense(cat.Id, checking.Id, "Internet", 80m, baseDate);
        var plan = await CreatePlan();
        await Projection(plan.Id).SkipProjectedItemAsync("Expense", expense.Id, baseDate);

        // Act
        var inReal = (await Projection(null).GetAccountProjectionAsync(checking.Id, 30)).ToList();

        // Assert — real budget still projects the occurrence (no plan leakage).
        Assert.Contains(inReal, p => p.Description == "Internet" && p.Date.Date == baseDate.Date);
    }
}
