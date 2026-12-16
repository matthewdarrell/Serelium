using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using Xunit;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests.Services;

public class LoanProjectionTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;

    public LoanProjectionTests()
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
    public async Task WorkspaceWithNoLoan_MatchesTheRecurrenceFixture()
    {
        var category = await AddCategory("Groceries");
        var checking = await AddChecking("Bills", 1000m);
        var savings = await AddSavings("Save", 200m);
        var expenseStart = DateTime.UtcNow.Date.AddDays(3);
        var incomeStart = DateTime.UtcNow.Date.AddDays(1);
        var transferStart = DateTime.UtcNow.Date.AddDays(4);

        await AddExpense(category.Id, checking.Id, "Rent", 100m, expenseStart);
        await AddIncome(category.Id, checking.Id, "Pay", 2000m, incomeStart);
        await AddTransfer(category.Id, checking.Id, savings.Id, "Sweep", 25m, transferStart);

        var today = DateTime.UtcNow.Date;
        var start = today.AddDays(-7);
        var end = today.AddDays(90);
        var rows = (await _projection.GetAccountProjectionAsync(checking.Id, 90)).ToList();

        Assert.DoesNotContain(rows, row => row.Type == "Loan");

        var expected = new List<(DateTime Date, decimal Amount, string Type)>();
        foreach (var date in RecurrenceCalculator.OccurrenceDates(expenseStart, null, "Monthly", null, start, end))
            expected.Add((date, -100m, "Expense"));
        foreach (var date in RecurrenceCalculator.OccurrenceDates(incomeStart, null, "Monthly", null, start, end))
            expected.Add((date, 2000m, "Income"));
        foreach (var date in RecurrenceCalculator.OccurrenceDates(transferStart, null, "Monthly", null, start, end))
            expected.Add((date, -25m, "Transfer"));

        var actual = rows.Where(row => row.Type != "Initial")
            .Select(row => (row.Date.Date, row.Amount, row.Type))
            .OrderBy(row => row.Date)
            .ThenBy(row => row.Type)
            .ToList();
        var ordered = expected
            .Select(row => (row.Date.Date, row.Amount, row.Type))
            .OrderBy(row => row.Date)
            .ThenBy(row => row.Type)
            .ToList();

        Assert.Equal(ordered, actual);
        Assert.Equal(1000m + ordered.Sum(row => row.Amount), rows[^1].RunningBalance);
    }

    [Fact]
    public async Task Loan_DebitsPayingAccount_AndTracksScheduleOnTheLoan()
    {
        var checking = await AddChecking("Bills", 500m);
        var day = PaymentDaySoon();
        var loan = await AddLoan("Auto", 250m, 100m, 0m, day, checking.Id);

        var checkingRows = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, 150));
        var loanRows = LoanRows(await _projection.GetAccountProjectionAsync(loan.Id, 150));

        Assert.Equal(new[] { -100m, -100m, -50m }, checkingRows.Select(row => row.Amount).ToArray());
        Assert.Equal(new[] { 100m, 100m, 50m }, loanRows.Select(row => row.Amount).ToArray());
        Assert.All(checkingRows, row => Assert.Equal("Auto payment", row.Description));
        Assert.All(checkingRows, row => Assert.Equal(loan.Id, row.SourceItemId));
        Assert.Equal(-150m, loanRows[0].RunningBalance);
        Assert.Equal(-50m, loanRows[1].RunningBalance);
        Assert.Equal(0m, loanRows[2].RunningBalance);
        Assert.Equal(checkingRows.Select(row => row.Date), loanRows.Select(row => row.Date));
    }

    [Fact]
    public async Task Loan_WithoutPaymentAccount_DoesNotDebitChecking()
    {
        var checking = await AddChecking("Bills", 500m);
        var loan = await AddLoan("Auto", 250m, 100m, 0m, PaymentDaySoon(), null);

        var checkingRows = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, 150));
        var loanRows = LoanRows(await _projection.GetAccountProjectionAsync(loan.Id, 150));

        Assert.Empty(checkingRows);
        Assert.Equal(3, loanRows.Count);
    }

    [Fact]
    public async Task LoanPayment_OnACreditCard_IncreasesDebt()
    {
        var card = await AddCard("Visa", 0m, 1000m);
        var day = PaymentDaySoon();
        await AddLoan("Auto", 100m, 100m, 0m, day, card.Id);
        var paymentDate = LoanAmortizationCalculator.NextPaymentDate(DateTime.UtcNow.Date, day);

        var balance = await _projection.GetProjectedBalanceAsync(card.Id, paymentDate);

        Assert.Equal(900m, balance);
    }

    [Fact]
    public async Task Skip_RemovesBothSides_AndLock_OverridesBothWithoutReamortizing()
    {
        var checking = await AddChecking("Bills", 500m);
        var day = PaymentDaySoon();
        var loan = await AddLoan("Auto", 250m, 100m, 0m, day, checking.Id);
        var first = LoanAmortizationCalculator.NextPaymentDate(DateTime.UtcNow.Date, day);
        var second = LoanAmortizationCalculator.AddPaymentMonth(first, day);

        await _projection.SkipProjectedItemAsync("Loan", loan.Id, first);
        var afterSkip = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, 150));
        Assert.DoesNotContain(afterSkip, row => row.Date.Date == first.Date);
        Assert.Contains(afterSkip, row => row.Date.Date == second.Date && row.Amount == -100m);
        Assert.DoesNotContain(LoanRows(await _projection.GetAccountProjectionAsync(loan.Id, 150)), row => row.Date.Date == first.Date);

        await _projection.UnskipProjectedItemAsync("Loan", loan.Id, first);
        await _projection.LockProjectedAmountAsync("Loan", loan.Id, first, loan.Id, 80m);

        var checkingLocked = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, 150));
        var loanLocked = LoanRows(await _projection.GetAccountProjectionAsync(loan.Id, 150));
        Assert.Equal(-80m, checkingLocked.Single(row => row.Date.Date == first.Date).Amount);
        Assert.Equal(80m, loanLocked.Single(row => row.Date.Date == first.Date).Amount);
        Assert.True(checkingLocked.Single(row => row.Date.Date == first.Date).IsLocked);
        Assert.Equal(-100m, checkingLocked.Single(row => row.Date.Date == second.Date).Amount);
        Assert.Equal(100m, loanLocked.Single(row => row.Date.Date == second.Date).Amount);
    }

    [Fact]
    public async Task OverdraftForecast_IncludesALoanPayment()
    {
        var checking = await AddChecking("Bills", 100m);
        var day = PaymentDaySoon();
        await AddLoan("Auto", 250m, 250m, 0m, day, checking.Id);
        var paymentDate = LoanAmortizationCalculator.NextPaymentDate(DateTime.UtcNow.Date, day);

        Assert.True(await _projection.WillAccountOverdraftAsync(checking.Id, 90));
        Assert.Equal(paymentDate, await _projection.GetNextOverdraftDateAsync(checking.Id, 90));

        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(90);
        var checkingId = (await _unitOfWork.Accounts.GetAllAsync()).OfType<CheckingAccount>().Single().Id;
        Assert.True(summaries[checkingId].WillOverdraft);

        var loan = (await _unitOfWork.Accounts.GetAllAsync()).OfType<LoanAccount>().Single();
        Assert.False(await _projection.WillAccountOverdraftAsync(loan.Id, 90));
        Assert.Null(await _projection.GetNextOverdraftDateAsync(loan.Id, 90));
        var loanSummary = summaries[loan.Id];
        Assert.False(loanSummary.WillOverdraft);
        Assert.Null(loanSummary.FirstOverdraftDate);
        Assert.Null(loanSummary.FirstOverdraftAmount);
        Assert.Null(loanSummary.WorstOverdraftDate);
        Assert.Null(loanSummary.WorstOverdraftAmount);
        Assert.Equal(0m, loanSummary.ProjectedBalance);
    }

    [Fact]
    public async Task Loan_IsNotAnOverdraft_WhenThePayingAccountStaysPositive()
    {
        var checking = await AddChecking("Bills", 10000m);
        var day = PaymentDaySoon();
        var loan = await AddLoan("Auto", 1000m, 100m, 0m, day, checking.Id);

        Assert.False(await _projection.WillAccountOverdraftAsync(checking.Id, 180));
        Assert.False(await _projection.WillAccountOverdraftAsync(loan.Id, 180));
        Assert.Null(await _projection.GetNextOverdraftDateAsync(loan.Id, 180));

        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(180);
        Assert.False(summaries[checking.Id].WillOverdraft);
        var loanSummary = summaries[loan.Id];
        Assert.False(loanSummary.WillOverdraft);
        Assert.Null(loanSummary.FirstOverdraftDate);
        Assert.Null(loanSummary.FirstOverdraftAmount);
        Assert.Null(loanSummary.WorstOverdraftDate);
        Assert.Null(loanSummary.WorstOverdraftAmount);
        Assert.True(loanSummary.ProjectedBalance < 0);
    }

    [Fact]
    public async Task DailySimpleLoan_PostsPrincipalOnTheLoan_AndTheFullPaymentOnChecking()
    {
        var checking = await AddChecking("Bills", 50000m);
        var loan = new LoanAccount
        {
            Name = "Personal Loan",
            LoanBalance = 27682.06m,
            Balance = -27682.06m,
            MonthlyPayment = 1078.33m,
            InterestRate = 12.40m,
            PaymentDay = 5,
            PaymentAccountId = checking.Id,
            InterestMethod = LoanInterestMethods.DailySimple,
            AccruedInterest = 94.04m,
            BalanceAsOfDate = new DateTime(2026, 12, 15),
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(loan);
        await _unitOfWork.SaveChangesAsync();

        var today = DateTime.UtcNow.Date;
        var schedule = LoanAmortizationCalculator.Calculate(
            loan.LoanBalance,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            today,
            interestMethod: loan.InterestMethod,
            accruedInterest: loan.AccruedInterest,
            balanceAsOfDate: loan.BalanceAsOfDate);
        var windowStart = today.AddDays(-7);
        var windowEnd = today.AddDays(100);
        var expected = schedule.Payments
            .Where(payment => payment.PaymentDate.Date >= windowStart && payment.PaymentDate.Date <= windowEnd)
            .ToList();
        Assert.NotEmpty(expected);
        Assert.Equal(1078.33m, expected[0].PaymentAmount);

        var checkingRows = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, 100));
        var loanRows = LoanRows(await _projection.GetAccountProjectionAsync(loan.Id, 100));

        Assert.Equal(expected.Select(payment => payment.PaymentDate.Date), loanRows.Select(row => row.Date.Date));
        Assert.Equal(expected.Select(payment => payment.PrincipalPortion), loanRows.Select(row => row.Amount));
        Assert.Equal(expected.Select(payment => -payment.PaymentAmount), checkingRows.Select(row => row.Amount));
        Assert.Equal(loanRows.Select(row => row.Date), checkingRows.Select(row => row.Date));

        var monthlyInterest = Math.Round(27682.06m * 12.40m / 100m / 12m, 2, MidpointRounding.AwayFromZero);
        Assert.NotEqual(1078.33m - monthlyInterest, loanRows[0].Amount);
    }

    private static List<ProjectionItem> LoanRows(IEnumerable<ProjectionItem> rows) =>
        rows.Where(row => row.Type == "Loan").OrderBy(row => row.Date).ToList();

    private static int PaymentDaySoon()
    {
        var today = DateTime.UtcNow.Date;
        var days = DateTime.DaysInMonth(today.Year, today.Month);
        return today.Day < days ? today.Day + 1 : 1;
    }

    private async Task<Category> AddCategory(string name)
    {
        var category = new Category { Name = name, Type = CategoryType.Fixed, IsActive = true };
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

    private async Task<CreditCardAccount> AddCard(string name, decimal debt, decimal limit)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            CurrentBalance = debt,
            CreditLimit = limit,
            Balance = limit - debt,
            StatementDay = 1,
            PaymentDate = 15,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<LoanAccount> AddLoan(
        string name,
        decimal balance,
        decimal payment,
        decimal apr,
        int paymentDay,
        int? paymentAccountId)
    {
        var loan = new LoanAccount
        {
            Name = name,
            LoanBalance = balance,
            Balance = -balance,
            MonthlyPayment = payment,
            InterestRate = apr,
            PaymentDay = paymentDay,
            PaymentAccountId = paymentAccountId,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(loan);
        await _unitOfWork.SaveChangesAsync();
        return loan;
    }

    private async Task AddExpense(int categoryId, int accountId, string name, decimal amount, DateTime start)
    {
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = accountId,
            StartDate = start,
            Frequency = "Monthly",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task AddIncome(int categoryId, int accountId, string name, decimal amount, DateTime start)
    {
        await _unitOfWork.Incomes.AddAsync(new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = accountId,
            StartDate = start,
            Frequency = "Monthly",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task AddTransfer(int categoryId, int fromId, int toId, string name, decimal amount, DateTime start)
    {
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = start,
            Frequency = "Monthly",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }
}
