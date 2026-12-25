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
/// The projection reads <see cref="LoanAmortizationCalculator.Calculate"/>, so a DailySimpleBusinessDay loan's
/// cash-flow dates must be the amortization schedule's shifted dates and a DailySimple loan's must not move.
/// Every date is derived from the clock-independent calendar, not from a fixed year.
/// </summary>
public class LoanBusinessDayProjectionTests : IDisposable
{
    private const int DaysAhead = 400;
    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;

    public LoanBusinessDayProjectionTests()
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

    /// <summary>A day of the month (at most 28) that is a Saturday at least three days from today.</summary>
    private static (int Day, DateTime Saturday) UpcomingSaturday()
    {
        var date = DateTime.UtcNow.Date.AddDays(3);
        while (date.DayOfWeek != DayOfWeek.Saturday || date.Day > 28)
            date = date.AddDays(1);
        return (date.Day, date);
    }

    [Fact]
    public async Task UserTracksASoFiLoan_ProjectedPaymentDatesMatchTheAmortizationScheduleExactly()
    {
        var checking = await AddChecking("Bills", 100000m);
        var (day, saturday) = UpcomingSaturday();
        var loan = await AddLoan("SoFi", checking.Id, day, LoanInterestMethods.DailySimpleBusinessDay);

        var schedule = LoanAmortizationCalculator.Calculate(
            loan.LoanBalance, loan.MonthlyPayment, loan.InterestRate, loan.PaymentDay, DateTime.UtcNow.Date,
            interestMethod: loan.InterestMethod);
        var window = schedule.Payments
            .Where(p => p.PaymentDate <= DateTime.UtcNow.Date.AddDays(DaysAhead))
            .ToList();

        var checkingRows = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead));
        var loanRows = LoanRows(await _projection.GetAccountProjectionAsync(loan.Id, DaysAhead));

        Assert.True(window.Count >= 12);
        Assert.Equal(window.Select(p => p.PaymentDate), checkingRows.Select(r => r.Date.Date));
        Assert.Equal(window.Select(p => p.PaymentDate), loanRows.Select(r => r.Date.Date));
        Assert.Equal(window.Select(p => -p.PaymentAmount), checkingRows.Select(r => r.Amount));
        Assert.Equal(window.Select(p => p.PrincipalPortion), loanRows.Select(r => r.Amount));

        Assert.Equal(UsBankCalendar.OnOrAfterBusinessDay(saturday), checkingRows[0].Date.Date);
        Assert.NotEqual(saturday, checkingRows[0].Date.Date);
        Assert.All(checkingRows, r => Assert.True(UsBankCalendar.IsBusinessDay(r.Date)));
        Assert.Contains(window, p => p.PaymentDate.Day != day);
    }

    [Fact]
    public async Task UserTracksTheSameLoanOnDailySimple_ProjectedPaymentDatesStayOnThePaymentDay()
    {
        var checking = await AddChecking("Bills", 100000m);
        var (day, saturday) = UpcomingSaturday();
        await AddLoan("Plain", checking.Id, day, LoanInterestMethods.DailySimple);

        var rows = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead));

        Assert.True(rows.Count >= 12);
        Assert.Equal(saturday, rows[0].Date.Date);
        Assert.All(rows, r => Assert.Equal(day, r.Date.Day));
        Assert.Contains(rows, r => !UsBankCalendar.IsBusinessDay(r.Date));
    }

    [Fact]
    public async Task UserSkipsAShiftedLoanPayment_ItIsKeyedOnTheShiftedDate()
    {
        var checking = await AddChecking("Bills", 100000m);
        var (day, saturday) = UpcomingSaturday();
        var loan = await AddLoan("SoFi", checking.Id, day, LoanInterestMethods.DailySimpleBusinessDay);
        var shifted = UsBankCalendar.OnOrAfterBusinessDay(saturday);

        var before = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead));
        Assert.Equal(shifted, before[0].Date.Date);

        await _projection.SkipProjectedItemAsync("Loan", loan.Id, shifted, null, "test skip");

        var after = LoanRows(await _projection.GetAccountProjectionAsync(checking.Id, DaysAhead));
        Assert.Equal(before.Count - 1, after.Count);
        Assert.DoesNotContain(after, r => r.Date.Date == shifted);
    }

    private static List<ProjectionItem> LoanRows(IEnumerable<ProjectionItem> rows) =>
        rows.Where(r => r.Type == "Loan").OrderBy(r => r.Date).ToList();

    private async Task<CheckingAccount> AddChecking(string name, decimal balance)
    {
        var account = new CheckingAccount { Name = name, Balance = balance, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.Categories.AddAsync(new Category { Name = "Loan", Type = CategoryType.Fixed, IsActive = true });
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<LoanAccount> AddLoan(string name, int paymentAccountId, int paymentDay, string method)
    {
        var loan = new LoanAccount
        {
            Name = name,
            LoanBalance = 20000m,
            Balance = -20000m,
            MonthlyPayment = 400m,
            InterestRate = 6.65m,
            PaymentDay = paymentDay,
            PaymentAccountId = paymentAccountId,
            InterestMethod = method,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(loan);
        await _unitOfWork.SaveChangesAsync();
        return loan;
    }
}
