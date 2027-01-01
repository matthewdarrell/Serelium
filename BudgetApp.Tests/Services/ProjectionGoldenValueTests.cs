using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Hand-computed running balances for representative cadences, locks, skips,
/// transfers, dynamic card payments, and loans. Dates are relative to UTC today
/// so the 7-day look-back does not pull extra rows into the ledger.
/// </summary>
public class ProjectionGoldenValueTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;
    private readonly DateTime _today = DateTime.UtcNow.Date;

    public ProjectionGoldenValueTests()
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

    [Theory]
    [InlineData("Weekly", 50, 28, 4, 800)]
    [InlineData("Biweekly", 100, 42, 3, 700)]
    [InlineData("Monthly", 200, 70, 3, 400)]
    [InlineData("Quarterly", 600, 200, 3, -800)]
    [InlineData("Yearly", 2400, 400, 2, -3800)]
    public async Task CheckingLedger_MatchesHandComputedBalance_ForEachCadence(
        string frequency, decimal amount, int daysAhead, int expectedHits, decimal expectedEnd)
    {
        var category = await AddCategory();
        var checking = await AddChecking(1000m);
        await AddExpense(category.Id, checking.Id, frequency + " bill", amount, _today.AddDays(1), frequency);

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, daysAhead)).ToList();
        var hits = rows.Where(r => r.Description == frequency + " bill").ToList();

        Assert.Equal(expectedHits, hits.Count);
        Assert.All(hits, hit => Assert.Equal(-amount, hit.Amount));
        Assert.Equal(expectedEnd, rows[^1].RunningBalance);

        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(daysAhead))[checking.Id];
        Assert.Equal(expectedEnd, summary.ProjectedBalance);
    }

    [Fact]
    public async Task WeeklySkip_LeavesTheSkippedWeekOutOfTheBalance()
    {
        var category = await AddCategory();
        var checking = await AddChecking(1000m);
        var expense = await AddExpense(category.Id, checking.Id, "Coffee", 75m, _today.AddDays(1), "Weekly");
        var skipDate = _today.AddDays(15); // third weekly hit: +1, +8, +15

        await _projection.SkipProjectedItemAsync("Expense", expense.Id, skipDate, checking.Id, "golden skip");

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 35)).ToList();
        var hits = rows.Where(r => r.Description == "Coffee").ToList();
        Assert.Equal(4, hits.Count); // +1,+8,+22,+29 within 35 days; +15 skipped
        Assert.DoesNotContain(hits, h => h.Date == skipDate);
        Assert.Equal(1000m - 4 * 75m, rows[^1].RunningBalance);
    }

    [Fact]
    public async Task BiweeklyLock_UsesTheLockedAmountOnce_ThenTheScheduledAmount()
    {
        var category = await AddCategory();
        var checking = await AddChecking(500m);
        var income = await AddIncome(category.Id, checking.Id, "Pay", 2000m, _today.AddDays(2), "Biweekly");
        var first = _today.AddDays(2);

        await _projection.LockProjectedAmountAsync("Income", income.Id, first, checking.Id, 1875.42m, "statement");

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 35)).ToList();
        var hits = rows.Where(r => r.Description == "Pay").ToList();
        Assert.Equal(3, hits.Count); // +2, +16, +30
        Assert.Equal(1875.42m, hits[0].Amount);
        Assert.Equal(2000m, hits[1].Amount);
        Assert.Equal(2000m, hits[2].Amount);
        Assert.Equal(500m + 1875.42m + 2000m + 2000m, rows[^1].RunningBalance);
    }

    [Fact]
    public async Task MonthlyTransferAndWeeklyExpense_MatchTheHandLedger()
    {
        var category = await AddCategory();
        var checking = await AddChecking(2000m);
        var savings = await AddSavings(0m);
        await AddExpense(category.Id, checking.Id, "Transit", 40m, _today.AddDays(1), "Weekly");
        await AddTransfer(category.Id, checking.Id, savings.Id, "Save", 300m, _today.AddDays(5), "Monthly");

        const int days = 56;
        var checkingRows = (await _projection.GetAccountProjectionAsync(checking.Id, days)).ToList();
        var savingsRows = (await _projection.GetAccountProjectionAsync(savings.Id, days)).ToList();

        var weeklyHits = checkingRows.Count(r => r.Description == "Transit");
        var transferHits = checkingRows.Count(r => r.Description == "Save");
        Assert.Equal(8, weeklyHits); // +1,+8,...,+50
        Assert.Equal(2, transferHits); // +5 and +5 next month, both inside 56 days
        Assert.Equal(2000m - 8 * 40m - 2 * 300m, checkingRows[^1].RunningBalance);
        Assert.Equal(2 * 300m, savingsRows[^1].RunningBalance);
    }

    [Fact]
    public async Task DynamicStatementPayment_PaysTheHandComputedStatement()
    {
        var category = await AddCategory();
        var checking = await AddChecking(5000m);
        var card = await AddCard(currentBalance: 800m, statementBalance: 800m, statementDay: 1, limit: 5000m);

        var payDay = _today.AddDays(10);
        await AddDynamicPayment(category.Id, checking.Id, card.Id, "StatementBalance", payDay);

        var checkingRows = (await _projection.GetAccountProjectionAsync(checking.Id, 20)).ToList();
        var payment = Assert.Single(checkingRows, r => r.Description.StartsWith("Pay card", StringComparison.Ordinal));

        // No new charges and no statement close between today and the payment, so the
        // stored statement balance of $800 is what leaves checking.
        Assert.Equal(-800m, payment.Amount);
        Assert.Equal(4200m, checkingRows.Last(r => r.EffectiveDate <= payDay).RunningBalance);
        Assert.Equal(4200m, checkingRows[^1].RunningBalance);
    }

    [Fact]
    public async Task LoanPayment_DebitsCheckingByTheScheduledAmount()
    {
        var checking = await AddChecking(1000m);
        var loan = new LoanAccount
        {
            Name = "Car",
            LoanBalance = 250m,
            Balance = -250m,
            MonthlyPayment = 100m,
            InterestRate = 0m,
            PaymentDay = Math.Min(28, _today.AddDays(3).Day),
            PaymentAccountId = checking.Id,
            StartDate = _today.AddMonths(-6),
            IsActive = true
        };
        _context.LoanAccounts.Add(loan);
        await _context.SaveChangesAsync();

        var nextPay = new DateTime(_today.Year, _today.Month, loan.PaymentDay, 0, 0, 0, DateTimeKind.Utc);
        if (nextPay <= _today)
            nextPay = nextPay.AddMonths(1);

        var daysAhead = (nextPay - _today).Days + 40;
        var checkingRows = (await _projection.GetAccountProjectionAsync(checking.Id, daysAhead)).ToList();
        var payments = checkingRows.Where(r => r.Amount < 0 && r.Description.Contains("Car", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(payments);
        Assert.Equal(-100m, payments[0].Amount);
        Assert.Equal(1000m + payments.Sum(p => p.Amount), checkingRows[^1].RunningBalance);
    }

    private DateTime NextDayOfMonth(int day)
    {
        var candidate = new DateTime(_today.Year, _today.Month, Math.Min(day, DateTime.DaysInMonth(_today.Year, _today.Month)), 0, 0, 0, DateTimeKind.Utc);
        return candidate;
    }

    private async Task<Category> AddCategory()
    {
        var category = new Category { Name = "Golden", Type = CategoryType.Fixed, Color = "#000000" };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();
        return category;
    }

    private async Task<CheckingAccount> AddChecking(decimal balance)
    {
        var account = new CheckingAccount { Name = "Checking", Balance = balance, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<SavingsAccount> AddSavings(decimal balance)
    {
        var account = new SavingsAccount { Name = "Savings", Balance = balance, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<CreditCardAccount> AddCard(decimal currentBalance, decimal statementBalance, int statementDay, decimal limit)
    {
        var card = new CreditCardAccount
        {
            Name = "Visa",
            CurrentBalance = currentBalance,
            StatementBalance = statementBalance,
            CreditLimit = limit,
            Balance = limit - currentBalance,
            StatementDay = statementDay,
            PaymentDate = 15,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(card);
        await _unitOfWork.SaveChangesAsync();
        return card;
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

    private async Task AddTransfer(int categoryId, int fromId, int toId, string name, decimal amount, DateTime start, string frequency)
    {
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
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
            Frequency = "Monthly",
            UseDynamicAmount = true,
            DynamicAmountType = type,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }
}
