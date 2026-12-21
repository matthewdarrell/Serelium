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
/// The summaries, the day-by-day rows, the projected balance, the overdraft checks, and cash flow
/// read one ledger. Bills run a few days late, so an occurrence from the 7-day look-back that is
/// not skipped and has no applied or proposed bank match is still expected: it is a past-due row
/// applied on today. A skipped or matched one is already in the stored balance and never counts.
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

    // ---------------- Past-due buffer ----------------

    [Fact]
    public async Task UnmatchedBillFromThreeDaysAgo_IsAPastDueRowOnToday_AndTheSummaryCountsIt()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Chase Checking", 4438.60m);
        var lateBillDate = _today.AddDays(-3);
        await AddExpense(category.Id, checking.Id, "Late bill", 559.22m, lateBillDate, "Monthly");
        await AddExpense(category.Id, checking.Id, "Big bill", 5000m, _today.AddDays(10), "");
        await AddIncome(category.Id, checking.Id, "Bonus", 8000m, _today.AddDays(20), "");

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead)).ToList();
        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(DaysAhead))[checking.Id];

        Assert.Equal("Initial", rows[0].Type);
        Assert.Equal(_today, rows[0].Date);
        Assert.Equal(_today, rows[0].EffectiveDate);
        Assert.False(rows[0].IsPastDue);
        Assert.Equal(4438.60m, rows[0].RunningBalance);

        var late = rows[1];
        Assert.Equal("Late bill", late.Description);
        Assert.True(late.IsPastDue);
        Assert.Equal(lateBillDate, late.Date);
        Assert.Equal(_today, late.EffectiveDate);
        Assert.Equal(3879.38m, late.RunningBalance);
        Assert.All(rows.Skip(2), row => Assert.False(row.IsPastDue));

        var laterBills = RecurrenceCalculator.OccurrenceDates(lateBillDate, null, "Monthly", null, _today, _today.AddDays(DaysAhead)).Count;
        var expectedEnd = 4438.60m - 559.22m - 5000m + 8000m - 559.22m * laterBills;
        Assert.Equal(expectedEnd, rows[^1].RunningBalance);
        Assert.Equal(expectedEnd, summary.ProjectedBalance);
        Assert.Equal(_today.AddDays(10), summary.FirstOverdraftDate);
        Assert.Equal(-1120.62m, summary.FirstOverdraftAmount);

        await AssertEveryPathAgrees();
    }

    [Fact]
    public async Task SkippedBillFromThreeDaysAgo_IsNotCountedAnywhere()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 4438.60m);
        var expense = await AddExpense(category.Id, checking.Id, "Paid bill", 559.22m, _today.AddDays(-3), "");

        await _projection.SkipProjectedItemAsync("Expense", expense.Id, _today.AddDays(-3));

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        Assert.Single(rows);
        Assert.Equal(4438.60m, (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id].ProjectedBalance);

        await _projection.UnskipProjectedItemAsync("Expense", expense.Id, _today.AddDays(-3));
        Assert.Equal(3879.38m, (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id].ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    [Theory]
    [InlineData(MatchStatuses.Applied, false)]
    [InlineData(MatchStatuses.Proposed, false)]
    [InlineData(MatchStatuses.Rejected, true)]
    [InlineData(MatchStatuses.Undone, true)]
    public async Task BankMatchOnAPastBill_AppliedOrProposedIsAlreadyInTheBalance(string status, bool stillExpected)
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 1000m);
        var billDate = _today.AddDays(-3);
        var expense = await AddExpense(category.Id, checking.Id, "Electric", 120m, billDate, "");
        await AddMatch(expense.Id, checking.Id, billDate, -125m, status);

        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id];

        Assert.Equal(stillExpected, rows.Any(row => row.Description == "Electric" && row.IsPastDue));
        Assert.Equal(stillExpected ? 880m : 1000m, summary.ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task PastIncomeAndBothSidesOfAPastTransfer_ArePastDueUntilSkipped()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 500m);
        var savings = await AddSavings("Savings", 100m);
        await AddIncome(category.Id, checking.Id, "Paycheck", 1000m, _today.AddDays(-1), "");
        var transfer = await AddTransfer(category.Id, checking.Id, savings.Id, "Sweep", 300m, _today.AddDays(-4));

        var checkingRows = (await _projection.GetAccountProjectionAsync(checking.Id, 30)).ToList();
        var savingsRows = (await _projection.GetAccountProjectionAsync(savings.Id, 30)).ToList();

        Assert.Equal(new[] { "Sweep", "Paycheck" }, checkingRows.Where(r => r.IsPastDue).Select(r => r.Description));
        Assert.Equal(1200m, checkingRows[^1].RunningBalance);
        Assert.Equal(400m, Assert.Single(savingsRows, r => r.IsPastDue).RunningBalance);
        Assert.All(checkingRows.Concat(savingsRows), row => Assert.Equal(_today, row.EffectiveDate));
        await AssertEveryPathAgrees(30);

        // The sweep landed in savings but has not left checking yet.
        await _projection.SkipProjectedItemAsync("Transfer", transfer.Id, _today.AddDays(-4), savings.Id);
        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(30);
        Assert.Equal(1200m, summaries[checking.Id].ProjectedBalance);
        Assert.Equal(100m, summaries[savings.Id].ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    // ---------------- Overdraft dates ----------------

    [Fact]
    public async Task PastDueBillThatOverdraws_IsFlaggedOnToday_NeverInThePast()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 100m);
        await AddExpense(category.Id, checking.Id, "Late rent", 300m, _today.AddDays(-2), "");

        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(30))[checking.Id];

        Assert.True(summary.WillOverdraft);
        Assert.Equal(_today, summary.FirstOverdraftDate);
        Assert.Equal(-200m, summary.FirstOverdraftAmount);
        Assert.Equal(_today, summary.WorstOverdraftDate);
        Assert.Equal(_today, await _projection.GetNextOverdraftDateAsync(checking.Id, 30));
        Assert.True(await _projection.WillAccountOverdraftAsync(checking.Id, 30));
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
        Assert.True(await _projection.WillAccountOverdraftAsync(checking.Id, 30));
        Assert.Equal(_today.AddDays(5), await _projection.GetNextOverdraftDateAsync(checking.Id, 30));
    }

    // ---------------- Credit cards ----------------

    [Fact]
    public async Task PastDueCardCharge_RaisesDebtOnToday_AndTheDynamicPaymentIncludesIt()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 5000m);
        var card = await AddCard("Visa", debt: 1000m, limit: 5000m);
        await AddExpense(category.Id, card.Id, "Weekly groceries", 100m, _today.AddDays(-2), "Weekly");
        await AddDynamicPayment(category.Id, checking.Id, card.Id, "CurrentBalance", _today.AddDays(3));

        var cardRows = (await _projection.GetAccountProjectionAsync(card.Id, 30)).ToList();

        var pastDue = Assert.Single(cardRows, r => r.IsPastDue);
        Assert.Equal(1100m, pastDue.CurrentDebt);
        Assert.Equal(3900m, pastDue.RunningBalance);
        Assert.Equal(1100m, cardRows.Single(r => r.Type == "Transfer").Amount);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task PastDueCardCharge_BeforeALookbackStatementClose_LandsOnTheNextStatement()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 5000m);
        var closeDate = _today.AddDays(-3);
        var card = await AddCard("Visa", debt: 1000m, limit: 5000m, statementBalance: 400m, statementDay: closeDate.Day);
        await AddExpense(category.Id, card.Id, "Late charge", 200m, _today.AddDays(-5), "");
        await AddDynamicPayment(category.Id, checking.Id, card.Id, "StatementBalance", _today.AddDays(2));

        var cardRows = (await _projection.GetAccountProjectionAsync(card.Id, 20)).ToList();

        Assert.Equal(1000m, cardRows[0].StatementBalance);
        var pastDue = Assert.Single(cardRows, r => r.IsPastDue);
        Assert.Equal(1200m, pastDue.CurrentDebt);
        Assert.Equal(1000m, pastDue.StatementBalance);
        var payment = cardRows.Single(r => r.Type == "Transfer");
        Assert.Equal(1000m, payment.Amount);
        Assert.Equal(200m, payment.CurrentDebt);
        await AssertEveryPathAgrees(20);
    }

    [Fact]
    public async Task PastCardPayment_CountsUntilItsCardSideIsSkipped()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 2000m);
        var card = await AddCard("Visa", debt: 900m, limit: 3000m);
        var payment = await AddTransfer(category.Id, checking.Id, card.Id, "Pay Visa", 500m, _today.AddDays(-2));

        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(30);
        Assert.Equal(1500m, summaries[checking.Id].ProjectedBalance);
        Assert.Equal(2600m, summaries[card.Id].ProjectedBalance);

        await _projection.SkipProjectedItemAsync("Transfer", payment.Id, _today.AddDays(-2));
        summaries = await _projection.GetAllAccountProjectionSummariesAsync(30);
        Assert.Equal(2000m, summaries[checking.Id].ProjectedBalance);
        Assert.Equal(2100m, summaries[card.Id].ProjectedBalance);
        await AssertEveryPathAgrees(30);
    }

    [Fact]
    public async Task NoLimitCard_SummaryBalanceMatchesTheRows()
    {
        var category = await AddCategory();
        var card = await AddCard("Charge card", debt: 4500m, limit: null);
        await AddExpense(category.Id, card.Id, "Late charge", 250m, _today.AddDays(-1), "");

        var rows = (await _projection.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var summary = (await _projection.GetAllAccountProjectionSummariesAsync(60))[card.Id];

        Assert.Equal(0m, summary.ProjectedBalance);
        Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
        Assert.False(summary.WillOverdraft);
        Assert.Equal(4750m, rows[^1].CurrentDebt);
    }

    // ---------------- Parity ----------------

    [Fact]
    public async Task EveryAccountTypeWithPastDueSkippedAndMatchedItems_EveryPathAgrees()
    {
        var category = await AddCategory();
        var checking = await AddChecking("Checking", 2500m);
        var savings = new SavingsAccount { Name = "Savings", Balance = 900m, Apy = 4.00m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(savings);
        var card = await AddCard("Visa", debt: 800m, limit: 2000m);
        card.AccruesInterest = true;
        card.Apr = 24.99m;
        await _unitOfWork.Accounts.AddAsync(new LoanAccount
        {
            Name = "Auto",
            LoanBalance = 3000m,
            Balance = -3000m,
            MonthlyPayment = 300m,
            InterestRate = 6m,
            PaymentDay = _today.AddDays(4).Day,
            PaymentAccountId = checking.Id,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        await AddExpense(category.Id, checking.Id, "Utilities", 140m, _today.AddDays(-5), "Monthly");
        var phone = await AddExpense(category.Id, checking.Id, "Phone", 80m, _today.AddDays(-6), "Monthly");
        await AddMatch(phone.Id, checking.Id, _today.AddDays(-6), -85m, MatchStatuses.Proposed);
        var gym = await AddExpense(category.Id, checking.Id, "Gym", 40m, _today.AddDays(-2), "Monthly");
        await _projection.SkipProjectedItemAsync("Expense", gym.Id, _today.AddDays(-2));
        await AddExpense(category.Id, card.Id, "Dining", 60m, _today.AddDays(-6), "Weekly");
        await AddIncome(category.Id, checking.Id, "Paycheck", 1800m, _today.AddDays(-4), "Biweekly");
        await AddIncome(category.Id, savings.Id, "Side gig", 75m, _today.AddDays(-1), "Monthly");
        await AddTransfer(category.Id, checking.Id, savings.Id, "Sweep", 200m, _today.AddDays(-2), "Monthly");
        await AddDynamicPayment(category.Id, checking.Id, card.Id, "CurrentBalance", _today.AddDays(-3), "Monthly");

        await AssertEveryPathAgrees();

        var checkingRows = (await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead)).ToList();
        var pastDue = checkingRows.Where(r => r.IsPastDue).Select(r => r.Description).ToList();
        Assert.Contains("Utilities", pastDue);
        Assert.Contains("Paycheck", pastDue);
        Assert.Contains("Sweep", pastDue);
        Assert.DoesNotContain("Phone", pastDue);
        Assert.DoesNotContain("Gym", pastDue);

        var cashFlow = (await _projection.GetCashFlowProjectionAsync(DaysAhead)).ToList();
        Assert.All(cashFlow, row => Assert.True(row.EffectiveDate >= _today));
        Assert.All(cashFlow, row => Assert.Equal(row.Date < _today, row.IsPastDue));
        var stored = (await _unitOfWork.Accounts.GetAllAsync()).Sum(a => a.Balance);
        Assert.Equal(stored + cashFlow.Sum(r => r.Amount), cashFlow[^1].RunningBalance);
        Assert.Equal(
            checkingRows.Where(r => r.Type != "Initial").Sum(r => r.Amount),
            cashFlow.Where(r => r.AccountName == "Checking").Sum(r => r.Amount));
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
            Assert.All(rows, row => Assert.True(row.EffectiveDate >= _today));
            Assert.All(rows, row => Assert.Equal(row.Date < _today, row.IsPastDue));
            Assert.All(rows.Where(r => r.IsPastDue), row => Assert.Equal(_today, row.EffectiveDate));
            Assert.Equal(rows.Select(r => r.EffectiveDate), rows.Select(r => r.EffectiveDate).OrderBy(d => d));
            Assert.Equal(
                rows.Select(Key),
                allRows.Where(row => row.AccountName == account.Name).Select(Key));

            Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
            Assert.Equal(summary.ProjectedBalance, await _projection.GetProjectedBalanceAsync(account.Id, _today.AddDays(daysAhead)));

            var tracks = account is not LoanAccount && (account is not CreditCardAccount card || card.CreditLimit.HasValue);
            var negative = tracks ? rows.Where(row => row.RunningBalance < 0).ToList() : new List<ProjectionItem>();
            Assert.Equal(negative.Count > 0, summary.WillOverdraft);
            Assert.Equal(negative.FirstOrDefault()?.EffectiveDate, summary.FirstOverdraftDate);
            Assert.Equal(negative.FirstOrDefault()?.RunningBalance, summary.FirstOverdraftAmount);
            Assert.Equal(negative.Count > 0 ? negative.Min(row => row.RunningBalance) : null, summary.WorstOverdraftAmount);
            Assert.True(summary.FirstOverdraftDate is null || summary.FirstOverdraftDate >= _today);
            Assert.Equal(summary.WillOverdraft, await _projection.WillAccountOverdraftAsync(account.Id, daysAhead));
            Assert.Equal(summary.FirstOverdraftDate, await _projection.GetNextOverdraftDateAsync(account.Id, daysAhead));
        }
    }

    private static (DateTime, DateTime, bool, string, decimal, decimal, string) Key(ProjectionItem row) =>
        (row.Date, row.EffectiveDate, row.IsPastDue, row.Description, row.Amount, row.RunningBalance, row.Type);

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

    private async Task<SavingsAccount> AddSavings(string name, decimal balance)
    {
        var account = new SavingsAccount { Name = name, Balance = balance, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<CreditCardAccount> AddCard(string name, decimal debt, decimal? limit, decimal? statementBalance = null, int statementDay = 1)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            CurrentBalance = debt,
            StatementBalance = statementBalance ?? debt,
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

    private async Task<Transfer> AddTransfer(int categoryId, int fromId, int toId, string name, decimal amount, DateTime start, string frequency = "")
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    private async Task AddDynamicPayment(int categoryId, int fromId, int cardId, string type, DateTime start, string frequency = "")
    {
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Pay card",
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = cardId,
            StartDate = start,
            Frequency = frequency,
            UseDynamicAmount = true,
            DynamicAmountType = type,
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task AddMatch(int expenseId, int accountId, DateTime occurrence, decimal charge, string status)
    {
        var posted = DateOnly.FromDateTime(occurrence.AddDays(1));
        var txn = new BankTransaction
        {
            ProviderTxnId = $"txn-{expenseId}-{status}",
            ProviderAccountId = "acct",
            AccountId = accountId,
            PostedDate = posted,
            Amount = charge,
            Name = "BANK CHARGE"
        };
        _context.BankTransactions.Add(txn);
        await _context.SaveChangesAsync();
        _context.TransactionMatches.Add(new TransactionMatch
        {
            BankTransactionId = txn.Id,
            ItemType = "Expense",
            ItemId = expenseId,
            OccurrenceDate = DateOnly.FromDateTime(occurrence),
            MatchKind = "Name",
            Status = status,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();
    }
}
