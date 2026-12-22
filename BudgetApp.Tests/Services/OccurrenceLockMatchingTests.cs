using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Bank matching reads a locked expense occurrence at its locked amount and on its locked payment
/// day, while the match and the skip keep the scheduled day as the occurrence key.
/// </summary>
public class OccurrenceLockMatchingTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;
    private readonly TransactionMatchService _matcher;
    private readonly DateTime _today = DateTime.UtcNow.Date;

    public OccurrenceLockMatchingTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        var planContext = new PlanContextService();
        _projection = new ProjectionService(_unitOfWork, planContext);
        _matcher = new TransactionMatchService(_unitOfWork, planContext, _projection);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task UnlockedBill_StatementAmountIsOnlyProposed()
    {
        var (checking, bill) = await SeedBill(200m, _today.AddDays(-1));
        await AddCharge(checking.Id, "v-1", _today.AddDays(-1), -217.77m);

        var run = await _matcher.MatchAsync(Day(-2), Day(0), dryRun: false);

        var proposed = Assert.Single(run.Proposed);
        Assert.Empty(run.Applied);
        Assert.Equal(TransactionMatchRules.AmountDiffersNote, proposed.Note);
        Assert.Equal(bill.Id, proposed.Expense.Id);
    }

    [Fact]
    public async Task LockedAtStatementAmount_SameChargeIsAnExactMatch_AndUndoBringsTheBillBack()
    {
        var billDay = _today.AddDays(-1);
        var (checking, bill) = await SeedBill(200m, billDay);
        await _projection.LockProjectedAmountAsync("Expense", bill.Id, billDay, null, 217.77m);
        await AddCharge(checking.Id, "v-1", billDay, -217.77m);

        var run = await _matcher.MatchAsync(Day(-2), Day(0), dryRun: false);

        var hit = Assert.Single(run.Applied);
        Assert.Empty(run.Proposed);
        Assert.Equal(MatchKinds.Exact, hit.Kind);
        Assert.Equal(0m, hit.AmountDelta);
        Assert.Equal(217.77m, hit.Expense.Amount);
        Assert.Equal(DateOnly.FromDateTime(billDay), hit.OccurrenceDate);

        var exception = Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
        Assert.True(exception.IsSkip);
        Assert.Equal(exception.Id, hit.RecurringItemExceptionId);
        Assert.Equal(billDay, exception.SkipDate);
        Assert.DoesNotContain(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Verizon");
        Assert.Equal(200m, (await _context.Expenses.AsNoTracking().SingleAsync()).Amount);

        await _matcher.UndoAsync(hit.MatchId!.Value);

        Assert.Empty(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
        var back = Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Verizon");
        Assert.Equal(-200m, back.Amount);
        Assert.False(back.IsLocked);
    }

    [Fact]
    public async Task ChargeNearTheLockedPaymentDay_MatchesAnOccurrenceScheduledOutsideTheWindow()
    {
        var scheduled = _today.AddDays(-20);
        var (checking, bill) = await SeedBill(200m, scheduled);
        await AddCharge(checking.Id, "v-1", _today.AddDays(-1), -200m);

        var unlocked = await _matcher.MatchAsync(Day(-2), Day(0), dryRun: true);
        Assert.Empty(unlocked.Applied);
        Assert.Empty(unlocked.Proposed);

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, null, dateOverride: _today.AddDays(-1));
        var run = await _matcher.MatchAsync(Day(-2), Day(0), dryRun: false);

        var hit = Assert.Single(run.Applied);
        Assert.Equal(DateOnly.FromDateTime(scheduled), hit.OccurrenceDate);
        var exception = Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
        Assert.True(exception.IsSkip);
        Assert.Equal(scheduled, exception.SkipDate);
        Assert.DoesNotContain(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Verizon");
    }

    [Fact]
    public async Task OccurrenceMovedFarFromTheCharge_IsNotMatched()
    {
        var scheduled = _today.AddDays(-1);
        var (checking, bill) = await SeedBill(200m, scheduled);
        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, null, dateOverride: _today.AddDays(20));
        await AddCharge(checking.Id, "v-1", scheduled, -200m);

        var run = await _matcher.MatchAsync(Day(-2), Day(0), dryRun: true);

        Assert.Empty(run.Applied);
        Assert.Empty(run.Proposed);
    }

    [Fact]
    public async Task ManualLinkToALockedOccurrence_ReportsDeltaAgainstTheLockedAmount()
    {
        var billDay = _today.AddDays(-1);
        var (checking, bill) = await SeedBill(200m, billDay);
        await _projection.LockProjectedAmountAsync("Expense", bill.Id, billDay, null, 217.77m);
        var txn = await AddCharge(checking.Id, "v-1", billDay, -220m);

        var linked = await _matcher.LinkManuallyAsync(txn.Id, bill.Id, DateOnly.FromDateTime(billDay));

        Assert.Equal(2.23m, linked.AmountDelta);
        Assert.True(Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync()).IsSkip);
    }

    private DateOnly Day(int offset) => DateOnly.FromDateTime(_today.AddDays(offset));

    private async Task<(CheckingAccount Checking, Expense Bill)> SeedBill(decimal amount, DateTime start)
    {
        var category = new Category { Name = "Utilities", Type = CategoryType.Fixed, IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        var checking = new CheckingAccount { Name = "Checking", Balance = 1000m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(checking);
        await _unitOfWork.SaveChangesAsync();

        var bill = new Expense
        {
            Name = "Verizon",
            Amount = amount,
            CategoryId = category.Id,
            PaymentAccountId = checking.Id,
            StartDate = start,
            Frequency = "",
            AmountPolicy = AmountPolicies.Fixed,
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(bill);
        await _unitOfWork.SaveChangesAsync();
        return (checking, bill);
    }

    private async Task<BankTransaction> AddCharge(int accountId, string providerId, DateTime posted, decimal amount)
    {
        var txn = new BankTransaction
        {
            ProviderTxnId = providerId,
            ProviderAccountId = "acct",
            AccountId = accountId,
            PostedDate = DateOnly.FromDateTime(posted),
            Amount = amount,
            Name = "VERIZON",
            FirstSeenUtc = DateTime.UtcNow,
            LastSeenUtc = DateTime.UtcNow
        };
        _context.BankTransactions.Add(txn);
        await _context.SaveChangesAsync();
        return txn;
    }
}
