using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Locking one expense or income occurrence to its actual amount and/or actual payment day keeps
/// the occurrence in the projection, leaves the recurring item alone, and flows through every
/// projection path (rows, summaries, balance, overdraft, cash flow, dynamic card payments).
/// </summary>
public class OccurrenceLockProjectionTests : IDisposable
{
    private const int DaysAhead = 90;

    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;
    private readonly DateTime _today = DateTime.UtcNow.Date;

    public OccurrenceLockProjectionTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _projection = new ProjectionService(_unitOfWork, new PlanContextService());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    // ---------------- Amount locks ----------------

    [Fact]
    public async Task UserLocksPhoneBillAtStatementAmount_RowStaysLocked_AndRecurringBillIsUnchanged()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var billDay = _today.AddDays(5);
        var phone = await AddExpense(category.Id, checking.Id, "AT&T", 200m, billDay, "Monthly");

        await _projection.LockProjectedAmountAsync("Expense", phone.Id, billDay, null, 217.77m);

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead)).ToList();
        var locked = Assert.Single(rows, r => r.Description == "AT&T" && r.Date == billDay);
        Assert.Equal(-217.77m, locked.Amount);
        Assert.True(locked.IsLocked);
        Assert.Equal(217.77m, locked.LockedAmount);
        Assert.Null(locked.OriginalDate);
        Assert.Equal(billDay, locked.OccurrenceDate);
        Assert.Equal(1000m - 217.77m, locked.RunningBalance);

        var next = Assert.Single(rows, r => r.Description == "AT&T" && r.Date == billDay.AddMonths(1));
        Assert.Equal(-200m, next.Amount);
        Assert.False(next.IsLocked);

        var stored = await _context.Expenses.AsNoTracking().SingleAsync(e => e.Id == phone.Id);
        Assert.Equal(200m, stored.Amount);
        Assert.Equal(billDay, stored.StartDate);

        var exception = await _context.RecurringItemExceptions.SingleAsync();
        Assert.Null(exception.AccountId);
        Assert.Equal(217.77m, exception.AmountOverride);
        Assert.Null(exception.DateOverride);
        Assert.True(exception.IsLock);

        await AssertEveryPathAgrees();
    }

    [Fact]
    public async Task UserLocksPaycheckAtActualAmount_IncomeRowUsesLockedAmount()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 100m);
        var payday = _today.AddDays(3);
        var income = await AddIncome(category.Id, checking.Id, "Paycheck", 2000m, payday, "Biweekly");

        await _projection.LockProjectedAmountAsync("Income", income.Id, payday, checking.Id, 1875.42m);

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead)).ToList();
        var locked = Assert.Single(rows, r => r.Description == "Paycheck" && r.Date == payday);
        Assert.Equal(1875.42m, locked.Amount);
        Assert.True(locked.IsLocked);
        Assert.Equal(1875.42m, locked.LockedAmount);
        Assert.Equal(2000m, Assert.Single(rows, r => r.Date == payday.AddDays(14)).Amount);
        Assert.Null((await _context.RecurringItemExceptions.SingleAsync()).AccountId);
        Assert.Equal(2000m, (await _context.Incomes.AsNoTracking().SingleAsync()).Amount);

        await AssertEveryPathAgrees();
    }

    [Fact]
    public async Task LockedPastDueBill_UsesLockedAmountOnToday()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 500m);
        var billDay = _today.AddDays(-2);
        var electric = await AddExpense(category.Id, checking.Id, "Electric", 120m, billDay, "");

        await _projection.LockProjectedAmountAsync("Expense", electric.Id, billDay, null, 143.10m);

        var row = Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Electric");
        Assert.True(row.IsPastDue);
        Assert.Equal(_today, row.EffectiveDate);
        Assert.Equal(-143.10m, row.Amount);
        Assert.Equal(356.90m, (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id].ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    // ---------------- Date overrides ----------------

    [Fact]
    public async Task BillScheduledThreeDaysAgo_MovedToTwoDaysAhead_IsUpcomingNotPastDue()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 300m);
        var scheduled = _today.AddDays(-3);
        var moved = _today.AddDays(2);
        var bill = await AddExpense(category.Id, checking.Id, "Water", 80m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, null, dateOverride: moved);

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        var row = Assert.Single(rows, r => r.Description == "Water");
        Assert.False(row.IsPastDue);
        Assert.Equal(moved, row.Date);
        Assert.Equal(moved, row.EffectiveDate);
        Assert.Equal(scheduled, row.OriginalDate);
        Assert.Equal(scheduled, row.OccurrenceDate);
        Assert.True(row.IsLocked);
        Assert.Equal(80m, row.LockedAmount);
        Assert.Equal(-80m, row.Amount);
        Assert.Equal(220m, (await _projection.GetProjectedBalanceAsync(checking.Id, _today.AddDays(30))));
        Assert.Equal(300m, (await _projection.GetProjectedBalanceAsync(checking.Id, moved.AddDays(-1))));

        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task BillScheduledInThreeDays_MovedToThreeDaysAgo_EntersThePastDueBuffer()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 50m);
        var scheduled = _today.AddDays(3);
        var moved = _today.AddDays(-3);
        var bill = await AddExpense(category.Id, checking.Id, "Gym", 75m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, 70m, dateOverride: moved);

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        var row = Assert.Single(rows, r => r.Description == "Gym");
        Assert.True(row.IsPastDue);
        Assert.Equal(moved, row.Date);
        Assert.Equal(_today, row.EffectiveDate);
        Assert.Equal(scheduled, row.OriginalDate);
        Assert.Equal(-70m, row.Amount);

        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id];
        Assert.True(summary.WillOverdraft);
        Assert.Equal(_today, summary.FirstOverdraftDate);
        Assert.Equal(-20m, summary.FirstOverdraftAmount);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task OccurrenceScheduledBeforeTheLookBack_MovedIntoIt_IsPastDue()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var scheduled = _today.AddDays(-10);
        var moved = _today.AddDays(-2);
        var bill = await AddExpense(category.Id, checking.Id, "Insurance", 150m, scheduled, "Monthly");

        Assert.DoesNotContain(await _projection.GetAccountProjectionAsync(checking.Id, 10), r => r.Description == "Insurance" && r.IsPastDue);

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, null, dateOverride: moved);

        var row = Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 10), r => r.Description == "Insurance");
        Assert.True(row.IsPastDue);
        Assert.Equal(moved, row.Date);
        Assert.Equal(scheduled, row.OccurrenceDate);
        await AssertEveryPathAgrees(10);
    }

    [Fact]
    public async Task OccurrenceMovedBeforeTheLookBack_DropsOut()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var scheduled = _today.AddDays(-2);
        var bill = await AddExpense(category.Id, checking.Id, "Streaming", 15m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, null, dateOverride: _today.AddDays(-9));

        Assert.DoesNotContain(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Streaming");
        Assert.Equal(1000m, (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id].ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task OccurrenceBeyondTheHorizon_MovedInside_IsCounted_AndOneMovedOutsideIsNot()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var beyond = _today.AddDays(35);
        var inside = _today.AddDays(20);
        var early = await AddExpense(category.Id, checking.Id, "Early", 40m, beyond, "");
        var late = await AddExpense(category.Id, checking.Id, "Late", 60m, inside, "");

        await _projection.LockProjectedAmountAsync("Expense", early.Id, beyond, null, null, dateOverride: _today.AddDays(25));
        await _projection.LockProjectedAmountAsync("Expense", late.Id, inside, null, null, dateOverride: _today.AddDays(40));

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        Assert.Equal(beyond, Assert.Single(rows, r => r.Description == "Early").OriginalDate);
        Assert.DoesNotContain(rows, r => r.Description == "Late");
        Assert.Equal(960m, rows[^1].RunningBalance);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task IncomeMovedToAnEarlierDay_LandsOnThatDay()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 0m);
        var scheduled = _today.AddDays(10);
        var moved = _today.AddDays(8);
        var income = await AddIncome(category.Id, checking.Id, "Bonus", 500m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Income", income.Id, scheduled, null, null, dateOverride: moved);

        var row = Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Bonus");
        Assert.Equal(moved, row.Date);
        Assert.Equal(scheduled, row.OriginalDate);
        Assert.Equal(500m, row.Amount);
        Assert.Equal(500m, await _projection.GetProjectedBalanceAsync(checking.Id, moved));
        Assert.Equal(0m, await _projection.GetProjectedBalanceAsync(checking.Id, moved.AddDays(-1)));
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task UpcomingBillsAndCashFlow_ShowTheLockedAmountAndDay()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var scheduled = _today.AddDays(4);
        var moved = _today.AddDays(6);
        var bill = await AddExpense(category.Id, checking.Id, "Internet", 70m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, 65.5m, dateOverride: moved);

        var upcoming = Assert.Single(await _projection.GetUpcomingBillsAsync(30));
        Assert.Equal(moved, upcoming.Date);
        Assert.Equal(scheduled, upcoming.OriginalDate);
        Assert.Equal(-65.5m, upcoming.Amount);

        var cash = Assert.Single(await _projection.GetCashFlowProjectionAsync(30));
        Assert.Equal(moved, cash.Date);
        Assert.Equal(scheduled, cash.OccurrenceDate);
        Assert.Equal(934.5m, cash.RunningBalance);
    }

    // ---------------- Unlock and skip ----------------

    [Fact]
    public async Task Unlock_RestoresTheScheduledAmountAndDay()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var scheduled = _today.AddDays(5);
        var bill = await AddExpense(category.Id, checking.Id, "Electric", 110m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, 131.25m, dateOverride: _today.AddDays(9));
        await _projection.UnlockProjectedAmountAsync("Expense", bill.Id, scheduled, null);

        var row = Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Electric");
        Assert.Equal(scheduled, row.Date);
        Assert.Null(row.OriginalDate);
        Assert.Equal(-110m, row.Amount);
        Assert.False(row.IsLocked);
        Assert.Null(row.LockedAmount);
        Assert.Empty(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
    }

    [Fact]
    public async Task SkippingALockedOccurrence_TurnsItIntoASkip_AndLockingAgainRestoresIt()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var scheduled = _today.AddDays(5);
        var bill = await AddExpense(category.Id, checking.Id, "Electric", 110m, scheduled, "");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, 131.25m, dateOverride: _today.AddDays(9));
        await _projection.SkipProjectedItemAsync("Expense", bill.Id, scheduled, null, "paid early");

        var exception = Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
        Assert.Null(exception.AmountOverride);
        Assert.Null(exception.DateOverride);
        Assert.True(exception.IsSkip);
        Assert.Equal("paid early", exception.Reason);
        Assert.DoesNotContain(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Electric");

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, null, 99m);
        Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
        Assert.Equal(-99m, Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Electric").Amount);
    }

    [Fact]
    public async Task LegacyExpenseExceptionWithAnAccountId_IsFoundByLockUnlockAndSkip()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var scheduled = _today.AddDays(5);
        var bill = await AddExpense(category.Id, checking.Id, "Electric", 110m, scheduled, "");
        _context.RecurringItemExceptions.Add(new RecurringItemException
        {
            ItemType = "Expense",
            ItemId = bill.Id,
            SkipDate = scheduled,
            AccountId = checking.Id,
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();

        await _projection.LockProjectedAmountAsync("Expense", bill.Id, scheduled, checking.Id, 125m);
        var exception = Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
        Assert.Null(exception.AccountId);
        Assert.Equal(125m, exception.AmountOverride);

        await _projection.UnlockProjectedAmountAsync("Expense", bill.Id, scheduled, checking.Id);
        Assert.Empty(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
    }

    [Fact]
    public async Task LockArguments_AreValidated()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var savings = await AddChecking("Savings", 0m);
        var day = _today.AddDays(5);
        var bill = await AddExpense(category.Id, checking.Id, "Electric", 110m, day, "");
        var transfer = await AddTransfer(category.Id, checking.Id, savings.Id, "Sweep", 50m, day);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _projection.LockProjectedAmountAsync("Expense", bill.Id, day, null, null));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _projection.LockProjectedAmountAsync("Transfer", transfer.Id, day, checking.Id, 40m, dateOverride: day.AddDays(1)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _projection.LockProjectedAmountAsync("Transfer", transfer.Id, day, null, 40m));
        Assert.Empty(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync());
    }

    [Fact]
    public async Task TransferLock_StillLocksOneSide()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var savings = await AddChecking("Savings", 0m);
        var day = _today.AddDays(5);
        var transfer = await AddTransfer(category.Id, checking.Id, savings.Id, "Sweep", 50m, day);

        await _projection.LockProjectedAmountAsync("Transfer", transfer.Id, day, checking.Id, 45m);

        var from = Assert.Single(await _projection.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Sweep");
        var to = Assert.Single(await _projection.GetAccountProjectionAsync(savings.Id, 30), r => r.Description == "Sweep");
        Assert.Equal(-45m, from.Amount);
        Assert.True(from.IsLocked);
        Assert.Null(from.OriginalDate);
        Assert.Equal(50m, to.Amount);
        Assert.False(to.IsLocked);
        Assert.Equal(checking.Id, Assert.Single(await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync()).AccountId);
    }

    // ---------------- Credit-card dynamic payoff ----------------

    [Fact]
    public async Task DynamicCardPayoff_PaysTheLockedChargeAmount()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 5000m);
        var card = await AddCard("Visa", debt: 0m, limit: 5000m, statementDay: 28);
        var chargeDay = _today.AddDays(2);
        var payDay = _today.AddDays(5);
        var charge = await AddExpense(category.Id, card.Id, "Phone", 200m, chargeDay, "");
        await AddDynamicPayment(category.Id, checking.Id, card.Id, "CurrentBalance", payDay);

        Assert.Equal(-200m, PaymentAmount(await _projection.GetAccountProjectionAsync(checking.Id, 30)));

        await _projection.LockProjectedAmountAsync("Expense", charge.Id, chargeDay, null, 217.77m);

        var checkingRows = await _projection.GetAccountProjectionAsync(checking.Id, 30);
        Assert.Equal(-217.77m, PaymentAmount(checkingRows));
        Assert.Equal(5000m - 217.77m, (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id].ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task DynamicCardPayoff_SkipsACardChargeMovedPastThePaymentDay()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 5000m);
        var card = await AddCard("Visa", debt: 0m, limit: 5000m, statementDay: 28);
        var chargeDay = _today.AddDays(2);
        var payDay = _today.AddDays(5);
        var charge = await AddExpense(category.Id, card.Id, "Phone", 200m, chargeDay, "");
        await AddDynamicPayment(category.Id, checking.Id, card.Id, "CurrentBalance", payDay);

        await _projection.LockProjectedAmountAsync("Expense", charge.Id, chargeDay, null, null, dateOverride: _today.AddDays(8));

        Assert.Equal(0m, PaymentAmount(await _projection.GetAccountProjectionAsync(checking.Id, 30)));
        var cardRows = (await _projection.GetAccountProjectionAsync(card.Id, 30)).ToList();
        Assert.Equal(200m, cardRows[^1].CurrentDebt);
        await AssertEveryPathAgrees(30);
    }

    // ---------------- Plan inheritance ----------------

    [Fact]
    public async Task RealBudgetExpenseLock_IsInheritedIntoAPlan()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var day = _today.AddDays(5);
        var bill = await AddExpense(category.Id, checking.Id, "Electric", 110m, day, "");
        await _projection.LockProjectedAmountAsync("Expense", bill.Id, day, null, 120m, dateOverride: day.AddDays(1));

        var plan = new BudgetPlan { Name = "What if", IsActive = true, CreatedDate = DateTime.UtcNow };
        _context.BudgetPlans.Add(plan);
        await _context.SaveChangesAsync();
        var planContext = new PlanContextService();
        planContext.SetActivePlan(plan.Id, plan.Name);
        var inPlan = new ProjectionService(_unitOfWork, planContext);

        var row = Assert.Single(await inPlan.GetAccountProjectionAsync(checking.Id, 30), r => r.Description == "Electric");
        Assert.Equal(-120m, row.Amount);
        Assert.Equal(day.AddDays(1), row.Date);
        Assert.Equal(day, row.OriginalDate);
    }

    // ---------------- Helpers ----------------

    private static decimal PaymentAmount(IEnumerable<ProjectionItem> rows) =>
        rows.Single(r => r.Type == "Transfer").Amount;

    private async Task AssertEveryPathAgrees(int daysAhead = DaysAhead)
    {
        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(daysAhead);
        var allRows = (await _projection.GetAllAccountsProjectionAsync(daysAhead)).ToList();
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).Where(a => a.IsActive).ToList();

        foreach (var account in accounts)
        {
            var rows = (await _projection.GetAccountProjectionAsync(account.Id, daysAhead)).ToList();
            var summary = summaries[account.Id];

            Assert.All(rows, row => Assert.True(row.EffectiveDate >= _today));
            Assert.All(rows, row => Assert.Equal(row.Date < _today, row.IsPastDue));
            Assert.Equal(
                rows.Select(Key),
                allRows.Where(row => row.AccountName == account.Name).Select(Key));
            Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
            Assert.Equal(summary.ProjectedBalance, await _projection.GetProjectedBalanceAsync(account.Id, _today.AddDays(daysAhead)));

            var tracks = account is not LoanAccount && (account is not CreditCardAccount card || card.CreditLimit.HasValue);
            var negative = tracks ? rows.Where(row => row.RunningBalance < 0).ToList() : new List<ProjectionItem>();
            Assert.Equal(negative.FirstOrDefault()?.EffectiveDate, summary.FirstOverdraftDate);
            Assert.Equal(summary.WillOverdraft, await _projection.WillAccountOverdraftAsync(account.Id, daysAhead));
            Assert.Equal(summary.FirstOverdraftDate, await _projection.GetNextOverdraftDateAsync(account.Id, daysAhead));
        }

        var cash = (await _projection.GetCashFlowProjectionAsync(daysAhead)).ToList();
        var startTotal = accounts.Sum(a => a.Balance);
        Assert.Equal(startTotal + cash.Sum(c => c.Amount), cash.Count == 0 ? startTotal : cash[^1].RunningBalance);
    }

    private static (DateTime, DateTime?, DateTime, bool, string, decimal, decimal, bool, decimal?) Key(ProjectionItem row) =>
        (row.Date, row.OriginalDate, row.EffectiveDate, row.IsPastDue, row.Description, row.Amount, row.RunningBalance, row.IsLocked, row.LockedAmount);

    private async Task<Category> AddCategory()
    {
        var category = new Category { Name = "Bills", Type = CategoryType.Fixed, IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();
        return category;
    }

    private async Task<CheckingAccount> AddChecking(string name, decimal balance)
    {
        var account = new CheckingAccount { Name = name, Balance = balance, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<CreditCardAccount> AddCard(string name, decimal debt, decimal? limit, int statementDay)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            CurrentBalance = debt,
            StatementBalance = debt,
            CreditLimit = limit,
            Balance = limit.HasValue ? limit.Value - debt : 0m,
            StatementDay = statementDay,
            PaymentDate = 15,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<Expense> AddExpense(int categoryId, int accountId, string name, decimal amount, DateTime start, string frequency)
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = accountId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
        return expense;
    }

    private async Task<Income> AddIncome(int categoryId, int accountId, string name, decimal amount, DateTime start, string frequency)
    {
        var income = new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = accountId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
        return income;
    }

    private async Task<Transfer> AddTransfer(int categoryId, int fromId, int toId, string name, decimal amount, DateTime start)
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = start,
            Frequency = "",
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    private async Task AddDynamicPayment(int categoryId, int fromId, int cardId, string type, DateTime start)
    {
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Pay card",
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = cardId,
            StartDate = start,
            Frequency = "",
            UseDynamicAmount = true,
            DynamicAmountType = type,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }
}
