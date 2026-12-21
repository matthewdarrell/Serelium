using BudgetApp.Application.Interfaces;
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
/// The summaries, the day-by-day rows, the projected balance, and the overdraft checks must
/// tell the same story. The trigger is an occurrence that already happened inside the
/// statement look-back week: the stored balance already includes it, so no path may apply it again.
/// </summary>
public class ProjectionLedgerConsistencyTests : IDisposable
{
    private const int DaysAhead = 365;

    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;
    private readonly DateTime _today = DateTime.UtcNow.Date;

    public ProjectionLedgerConsistencyTests()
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

    [Fact]
    public async Task UserWithABillPaidThreeDaysAgo_RowsAndSummaryAgreeToTheCent()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Chase Checking", 4438.60m);
        var recentBillStart = _today.AddDays(-3);
        await AddExpense(category.Id, checking.Id, "Already paid", 559.22m, recentBillStart, "Monthly");
        await AddExpense(category.Id, checking.Id, "Big bill", 5000m, _today.AddDays(10), "");
        await AddIncome(category.Id, checking.Id, "Bonus", 8000m, _today.AddDays(20), "");

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead)).ToList();
        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(DaysAhead))[checking.Id];

        var start = Assert.IsType<ProjectionItem>(rows[0]);
        Assert.Equal("Initial", start.Type);
        Assert.Equal(_today, start.Date);
        Assert.Equal(4438.60m, start.RunningBalance);
        Assert.All(rows, row => Assert.True(row.Date >= _today, $"{row.Description} on {row.Date:yyyy-MM-dd} is before today"));
        Assert.DoesNotContain(rows, row => row.Date == recentBillStart);

        var futureBills = RecurrenceCalculator.OccurrenceDates(recentBillStart, null, "Monthly", null, _today, _today.AddDays(DaysAhead)).Count;
        var expectedEnd = 4438.60m - 5000m + 8000m - 559.22m * futureBills;
        Assert.Equal(expectedEnd, rows[^1].RunningBalance);
        Assert.Equal(expectedEnd, summary.ProjectedBalance);

        Assert.True(summary.WillOverdraft);
        Assert.Equal(_today.AddDays(10), summary.FirstOverdraftDate);
        Assert.Equal(-561.40m, summary.FirstOverdraftAmount);
        Assert.Equal(rows.Min(row => row.RunningBalance), summary.WorstOverdraftAmount);
        Assert.Equal(rows.First(row => row.RunningBalance == summary.WorstOverdraftAmount).Date, summary.WorstOverdraftDate);

        Assert.Equal(expectedEnd, await _projection.GetProjectedBalanceAsync(checking.Id, _today.AddDays(DaysAhead)));
        Assert.True(await _projection.WillAccountOverdraftAsync(checking.Id, DaysAhead));
        Assert.Equal(_today.AddDays(10), await _projection.GetNextOverdraftDateAsync(checking.Id, DaysAhead));

        await AssertEveryPathAgrees();
    }

    [Fact]
    public async Task UserWithACardChargeInTheLookbackWeek_DynamicPaymentUsesOnlyTheStoredDebt()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 5000m);
        var card = await AddCard("Visa", debt: 1000m, limit: 5000m);
        await AddExpense(category.Id, card.Id, "Weekly groceries", 100m, _today.AddDays(-2), "Weekly");
        var paymentDate = _today.AddDays(3);
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Pay Visa",
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = card.Id,
            StartDate = paymentDate,
            Frequency = "",
            UseDynamicAmount = true,
            DynamicAmountType = "CurrentBalance",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        var cardRows = (await _projection.GetAccountProjectionAsync(card.Id, 30)).ToList();
        var checkingRows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();

        Assert.Equal(1000m, cardRows.Single(row => row.Type == "Transfer").Amount);
        Assert.Equal(-1000m, checkingRows.Single(row => row.Type == "Transfer").Amount);
        Assert.Equal(4000m, cardRows[0].RunningBalance);
        Assert.Equal(5000m, cardRows.Single(row => row.Type == "Transfer").RunningBalance);

        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task UserAlreadyOverdrawnToday_IsFlaggedTodayEverywhere()
    {
        var checking = await AddChecking("Overdrawn", -50m);

        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id];

        Assert.True(summary.WillOverdraft);
        Assert.Equal(_today, summary.FirstOverdraftDate);
        Assert.Equal(-50m, summary.FirstOverdraftAmount);
        Assert.Equal(-50m, summary.ProjectedBalance);
        Assert.True(await _projection.WillAccountOverdraftAsync(checking.Id, 30));
        Assert.Equal(_today, await _projection.GetNextOverdraftDateAsync(checking.Id, 30));
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task UserWhoDipsBelowZeroAndRecovers_OverdraftHelpersMatchTheSummary()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 100m);
        await AddExpense(category.Id, checking.Id, "Rent", 300m, _today.AddDays(5), "");
        await AddIncome(category.Id, checking.Id, "Pay", 1000m, _today.AddDays(8), "");

        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id];

        Assert.Equal(800m, summary.ProjectedBalance);
        Assert.True(summary.WillOverdraft);
        Assert.True(await _projection.WillAccountOverdraftAsync(checking.Id, 30));
        Assert.Equal(_today.AddDays(5), await _projection.GetNextOverdraftDateAsync(checking.Id, 30));
    }

    [Fact]
    public async Task UserWithANoLimitCard_SummaryBalanceMatchesTheRows()
    {
        var category = await AddCategory();
        var card = await AddCard("Charge card", debt: 4500m, limit: null);
        await AddExpense(category.Id, card.Id, "Old charge", 250m, _today.AddDays(-1), "Monthly");

        var rows = (await _projection.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(60))[card.Id];

        Assert.Equal(0m, summary.ProjectedBalance);
        Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
        Assert.False(summary.WillOverdraft);
        Assert.Equal(4500m, rows[0].CurrentDebt);
        Assert.Equal(4750m, rows[^1].CurrentDebt);
    }

    [Fact]
    public async Task UserWithEveryAccountTypeAndLookbackOccurrences_EveryPathAgrees()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 2500m);
        var savings = new SavingsAccount { Name = "Savings", Balance = 900m, Apy = 4.00m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(savings);
        var card = await AddCard("Visa", debt: 800m, limit: 2000m);
        card.AccruesInterest = true;
        card.Apr = 24.99m;
        var loan = new LoanAccount
        {
            Name = "Auto",
            LoanBalance = 3000m,
            Balance = -3000m,
            MonthlyPayment = 300m,
            InterestRate = 6m,
            PaymentDay = _today.AddDays(4).Day,
            PaymentAccountId = checking.Id,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(loan);
        await _unitOfWork.SaveChangesAsync();

        await AddExpense(category.Id, checking.Id, "Utilities", 140m, _today.AddDays(-5), "Monthly");
        await AddExpense(category.Id, card.Id, "Dining", 60m, _today.AddDays(-6), "Weekly");
        await AddIncome(category.Id, checking.Id, "Paycheck", 1800m, _today.AddDays(-4), "Biweekly");
        await AddIncome(category.Id, savings.Id, "Side gig", 75m, _today.AddDays(-1), "Monthly");
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Sweep",
            Amount = 200m,
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = savings.Id,
            StartDate = _today.AddDays(-2),
            Frequency = "Monthly",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        await AssertEveryPathAgrees();

        var cashFlow = (await _projection.GetCashFlowProjectionAsync(DaysAhead)).ToList();
        Assert.All(cashFlow, row => Assert.True(row.Date >= _today));
    }

    /// <summary>
    /// For every active account: the summary is read off the same rows that
    /// GET /projections/accounts/{id} and /all-projections show, and the single-account
    /// balance and overdraft helpers return the same values.
    /// </summary>
    private async Task AssertEveryPathAgrees(int daysAhead = DaysAhead)
    {
        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(daysAhead);
        var allRows = (await _projection.GetAllAccountsProjectionAsync(daysAhead)).ToList();
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).Where(a => a.IsActive).ToList();

        Assert.Equal(accounts.Count, summaries.Count);
        foreach (var account in accounts)
        {
            var rows = (await _projection.GetAccountProjectionAsync(account.Id, daysAhead)).ToList();
            var summary = summaries[account.Id];

            Assert.Equal("Initial", rows[0].Type);
            Assert.Equal(_today, rows[0].Date);
            Assert.All(rows, row => Assert.True(row.Date >= _today));
            Assert.Equal(
                rows.Select(Key),
                allRows.Where(row => row.AccountName == account.Name).Select(Key));

            Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
            Assert.Equal(summary.ProjectedBalance, await _projection.GetProjectedBalanceAsync(account.Id, _today.AddDays(daysAhead)));

            var tracks = account is not LoanAccount && (account is not CreditCardAccount card || card.CreditLimit.HasValue);
            var negative = tracks ? rows.Where(row => row.RunningBalance < 0).ToList() : new List<ProjectionItem>();
            Assert.Equal(negative.Count > 0, summary.WillOverdraft);
            Assert.Equal(negative.FirstOrDefault()?.Date, summary.FirstOverdraftDate);
            Assert.Equal(negative.FirstOrDefault()?.RunningBalance, summary.FirstOverdraftAmount);
            Assert.Equal(negative.Count > 0 ? negative.Min(row => row.RunningBalance) : null, summary.WorstOverdraftAmount);
            Assert.Equal(summary.WillOverdraft, await _projection.WillAccountOverdraftAsync(account.Id, daysAhead));
            Assert.Equal(summary.FirstOverdraftDate, await _projection.GetNextOverdraftDateAsync(account.Id, daysAhead));
        }
    }

    private static (DateTime, string, decimal, decimal, string) Key(ProjectionItem row) =>
        (row.Date, row.Description, row.Amount, row.RunningBalance, row.Type);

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

    private async Task<CreditCardAccount> AddCard(string name, decimal debt, decimal? limit)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            CurrentBalance = debt,
            StatementBalance = debt,
            CreditLimit = limit,
            Balance = limit.HasValue ? limit.Value - debt : 0m,
            StatementDay = 1,
            PaymentDate = 15,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task AddExpense(int categoryId, int accountId, string name, decimal amount, DateTime start, string frequency)
    {
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = accountId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task AddIncome(int categoryId, int accountId, string name, decimal amount, DateTime start, string frequency)
    {
        await _unitOfWork.Incomes.AddAsync(new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = accountId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }
}
