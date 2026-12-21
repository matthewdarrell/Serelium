using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Interest flowing through the real projection engine. Dates are relative to UTC today, so each
/// expectation is the hand formula over the day count between today and the posting date.
/// </summary>
public class InterestProjectionTests : IDisposable
{
    private const decimal CardRate = 0.2499m / 365m;
    private readonly BudgetDbContext _context;
    private readonly UnitOfWork _unitOfWork;
    private readonly PlanOverlayService _overlay = new();
    private readonly DateTime _today = DateTime.UtcNow.Date;

    public InterestProjectionTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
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

    private ProjectionService Projection(int? planId = null)
    {
        _context.SetPlanContext(planId);
        var plans = new PlanContextService();
        if (planId.HasValue) plans.SetActivePlan(planId.Value, "What-If");
        return new ProjectionService(_unitOfWork, plans, _overlay);
    }

    private static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static double DailyApy(double apyPercent) => Math.Pow(1 + apyPercent / 100, 1d / 365) - 1;

    /// <summary>
    /// A posting day whose first occurrence is today + offset, where offset is in [minOffset, minOffset + 3]
    /// and the day of month is at most 28, so no month-end clamping can move it earlier.
    /// </summary>
    private (int Day, DateTime Date, int DaysAccrued) PostingAhead(int minOffset)
    {
        for (var offset = minOffset; ; offset++)
        {
            var date = _today.AddDays(offset);
            if (date.Day <= 28)
                return (date.Day, date, offset + 1);
        }
    }

    private static List<ProjectionItem> InterestRows(IEnumerable<ProjectionItem> rows)
        => rows.Where(r => r.Type == ProjectionService.InterestTransactionType).ToList();

    // ---------------- Savings ----------------

    [Fact]
    public async Task SavingsWithApy_PostsCompoundedInterestOnThePostingDay()
    {
        var posting = PostingAhead(10);
        var savings = await AddSavings("HYSA", 10_000m, 4.00m, posting.Day);

        var rows = (await Projection().GetAccountProjectionAsync(savings.Id, 60)).ToList();

        var interest = InterestRows(rows);
        Assert.NotEmpty(interest);
        var first = interest[0];
        var r = DailyApy(4.00);
        var expected = Round2((decimal)(10_000 * (Math.Pow(1 + r, posting.DaysAccrued) - 1)));
        Assert.Equal(posting.Date, first.Date);
        Assert.Equal(expected, first.Amount);
        Assert.Equal(ProjectionService.InterestEarnedDescription, first.Description);
        Assert.False(first.CanSkip);
        Assert.Null(first.SourceItemId);
        Assert.Equal(10_000m + expected, first.RunningBalance);
    }

    [Fact]
    public async Task SavingsWithIncomeMidCycle_UsesBlendedDailyBalance()
    {
        var posting = PostingAhead(20);
        var savings = await AddSavings("HYSA", 5_000m, 4.00m, posting.Day);
        var category = await AddCategory();
        await AddOneTimeIncome(category.Id, savings.Id, "Bonus", 5_000m, _today.AddDays(10));

        var rows = (await Projection().GetAccountProjectionAsync(savings.Id, 40)).ToList();

        var r = DailyApy(4.00);
        var after = posting.DaysAccrued - 10;
        var expected = Round2((decimal)((5000 * Math.Pow(1 + r, 10) + 5000) * Math.Pow(1 + r, after) - 10_000));
        var first = InterestRows(rows)[0];
        Assert.Equal(posting.Date, first.Date);
        Assert.Equal(expected, first.Amount);
    }

    [Fact]
    public async Task SavingsProjection_MatchesTheCalculatorOverAFullYear()
    {
        var savings = await AddSavings("HYSA", 10_000m, 4.00m, null);
        var category = await AddCategory();
        await AddMonthlyExpense(category.Id, savings.Id, "Withdrawal", 300m, _today.AddDays(5));

        var rows = (await Projection().GetAccountProjectionAsync(savings.Id, 365)).ToList();

        var flows = rows.Where(r => r.Type == "Expense" && r.Date >= _today).Select(r => (r.Date, r.Amount));
        var expected = InterestAccrualCalculator.Project(
            InterestAccrualCalculator.ForDeposit(4.00m, null, 10_000m)!, _today, _today.AddDays(365), flows);
        var actual = InterestRows(rows);
        Assert.Equal(expected.Select(p => (p.Date, p.Amount)), actual.Select(r => (r.Date, r.Amount)));
        Assert.All(actual, r => Assert.Equal(DateTime.DaysInMonth(r.Date.Year, r.Date.Month), r.Date.Day));
    }

    [Fact]
    public async Task CheckingWithApy_EarnsInterestToo()
    {
        var posting = PostingAhead(5);
        var checking = await AddChecking("Interest Checking", 2_000m, 1.00m, posting.Day);

        var interest = InterestRows(await Projection().GetAccountProjectionAsync(checking.Id, 30));

        var r = DailyApy(1.00);
        Assert.Equal(Round2((decimal)(2000 * (Math.Pow(1 + r, posting.DaysAccrued) - 1))), interest[0].Amount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task AccountWithoutApy_ProjectsExactlyAsBefore(int? apy)
    {
        var category = await AddCategory();
        var plain = await AddSavings("Plain", 1_000m, null, null);
        var configured = await AddSavings("Configured", 1_000m, apy, 15);
        await AddMonthlyExpense(category.Id, plain.Id, "Bill", 50m, _today.AddDays(3));
        await AddMonthlyExpense(category.Id, configured.Id, "Bill", 50m, _today.AddDays(3));

        var plainRows = (await Projection().GetAccountProjectionAsync(plain.Id, 120)).ToList();
        var configuredRows = (await Projection().GetAccountProjectionAsync(configured.Id, 120)).ToList();

        Assert.Empty(InterestRows(configuredRows));
        Assert.Equal(
            plainRows.Select(r => (r.Date, r.Amount, r.Type, r.RunningBalance)),
            configuredRows.Select(r => (r.Date, r.Amount, r.Type, r.RunningBalance)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-500)]
    public async Task SavingsAtOrBelowZero_EarnsNothing(int balance)
    {
        var savings = await AddSavings("Empty", balance, 4.00m, null);

        Assert.Empty(InterestRows(await Projection().GetAccountProjectionAsync(savings.Id, 120)));
    }

    // ---------------- Credit cards ----------------

    [Fact]
    public async Task CardCarryingBalance_PostsAprChargeAndIncreasesDebt()
    {
        var posting = PostingAhead(10);
        var card = await AddCard("Visa", 5_000m, 10_000m, accrues: true, apr: 24.99m, postingDay: posting.Day);

        var rows = (await Projection().GetAccountProjectionAsync(card.Id, 45)).ToList();

        var first = InterestRows(rows)[0];
        var expected = Round2(5_000m * CardRate * posting.DaysAccrued);
        Assert.Equal(posting.Date, first.Date);
        Assert.Equal(-expected, first.Amount);
        Assert.Equal(ProjectionService.InterestChargeDescription, first.Description);
        Assert.Equal(5_000m + expected, first.CurrentDebt);
        Assert.Equal(10_000m - 5_000m - expected, first.AvailableCredit);
        Assert.False(first.CanSkip);
    }

    [Fact]
    public async Task CardPaidMidCycle_AccruesTwoPartInterest()
    {
        var posting = PostingAhead(20);
        var card = await AddCard("Visa", 5_000m, 10_000m, accrues: true, apr: 24.99m, postingDay: posting.Day);
        var checking = await AddChecking("Bills", 10_000m, null, null);
        var category = await AddCategory();
        await AddOneTimeTransfer(category.Id, checking.Id, card.Id, "Pay down", 2_000m, _today.AddDays(10));

        var first = InterestRows(await Projection().GetAccountProjectionAsync(card.Id, 40))[0];

        var expected = Round2((5_000m * 10 + 3_000m * (posting.DaysAccrued - 10)) * CardRate);
        Assert.Equal(-expected, first.Amount);
    }

    [Fact]
    public async Task CardNotOptedIn_AccruesNothingEvenWithApr()
    {
        var card = await AddCard("Visa", 5_000m, 10_000m, accrues: false, apr: 24.99m, postingDay: 15);

        Assert.Empty(InterestRows(await Projection().GetAccountProjectionAsync(card.Id, 120)));
    }

    [Fact]
    public async Task CardUnpaidInterest_CompoundsIntoNextCycle()
    {
        var posting = PostingAhead(5);
        var card = await AddCard("Visa", 5_000m, 20_000m, accrues: true, apr: 24.99m, postingDay: posting.Day);

        var interest = InterestRows(await Projection().GetAccountProjectionAsync(card.Id, 70));

        var p1 = Round2(5_000m * CardRate * posting.DaysAccrued);
        var nextDate = posting.Date.AddMonths(1);
        var p2 = Round2((5_000m + p1) * CardRate * (nextDate - posting.Date).Days);
        Assert.Equal(-p1, interest[0].Amount);
        Assert.Equal(nextDate, interest[1].Date);
        Assert.Equal(-p2, interest[1].Amount);
        Assert.True(p2 > Round2(5_000m * CardRate * (nextDate - posting.Date).Days));
    }

    [Fact]
    public async Task DynamicCurrentBalancePayment_AfterPosting_PaysTheInterestAndStopsAccrual()
    {
        var posting = PostingAhead(5);
        var card = await AddCard("Visa", 1_000m, 5_000m, accrues: true, apr: 24.99m, postingDay: posting.Day);
        var checking = await AddChecking("Bills", 10_000m, null, null);
        var category = await AddCategory();
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Card payment",
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = card.Id,
            StartDate = posting.Date.AddDays(1),
            Frequency = "Monthly",
            UseDynamicAmount = true,
            DynamicAmountType = "CurrentBalance",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        var rows = (await Projection().GetAccountProjectionAsync(card.Id, 90)).ToList();

        var p1 = Round2(1_000m * CardRate * posting.DaysAccrued);
        var interest = InterestRows(rows);
        Assert.Equal(-p1, Assert.Single(interest).Amount);
        var payment = rows.First(r => r.Type == "Transfer");
        Assert.Equal(posting.Date.AddDays(1), payment.Date);
        Assert.Equal(1_000m + p1, payment.Amount);
        Assert.Equal(0m, payment.CurrentDebt);
    }

    [Fact]
    public async Task InterestPostedOnStatementDay_IsPartOfThatStatement()
    {
        var posting = PostingAhead(5);
        var card = await AddCard("Visa", 1_000m, 5_000m, accrues: true, apr: 24.99m, postingDay: null, statementDay: posting.Day);

        var rows = (await Projection().GetAccountProjectionAsync(card.Id, 30)).ToList();

        var close = rows.First(r => r.Type == "StatementClose" && r.Date == posting.Date);
        var charge = InterestRows(rows)[0];
        Assert.Equal(posting.Date, charge.Date);
        Assert.True(rows.IndexOf(charge) > rows.IndexOf(close));
        Assert.Equal(1_000m, close.StatementBalance);
        Assert.Equal(1_000m - charge.Amount, charge.StatementBalance);
    }

    [Fact]
    public async Task DynamicStatementBalancePayment_IncludesInterestChargedAtClose()
    {
        var posting = PostingAhead(5);
        var card = await AddCard("Visa", 1_000m, 5_000m, accrues: true, apr: 24.99m, postingDay: null, statementDay: posting.Day);
        var checking = await AddChecking("Bills", 10_000m, null, null);
        var category = await AddCategory();
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = "Statement pay",
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = card.Id,
            StartDate = posting.Date.AddDays(2),
            Frequency = "Monthly",
            UseDynamicAmount = true,
            DynamicAmountType = "StatementBalance",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        var rows = (await Projection().GetAccountProjectionAsync(card.Id, 30)).ToList();

        var p1 = Round2(1_000m * CardRate * posting.DaysAccrued);
        Assert.Equal(1_000m + p1, rows.First(r => r.Type == "Transfer").Amount);
    }

    [Fact]
    public async Task PromoApr_ChargesNothingThroughEndDate_ThenAccruesTheDayAfter()
    {
        var posting = PostingAhead(15);
        var promoEnd = _today.AddDays(5);
        var card = await AddCard("Promo", 5_000m, 10_000m, accrues: true, apr: 24.99m, postingDay: posting.Day, promoEnd: promoEnd);

        var first = InterestRows(await Projection().GetAccountProjectionAsync(card.Id, 40))[0];

        // Today .. today+5 are promo days (6 days); accrual starts today+6.
        Assert.Equal(-Round2(5_000m * CardRate * (posting.DaysAccrued - 6)), first.Amount);
    }

    [Fact]
    public async Task PromoCoveringTheHorizon_ChargesNothing()
    {
        var card = await AddCard("Promo", 5_000m, 10_000m, accrues: true, apr: 24.99m, postingDay: 15, promoEnd: _today.AddDays(400));

        Assert.Empty(InterestRows(await Projection().GetAccountProjectionAsync(card.Id, 365)));
    }

    // ---------------- Summaries, balances, cash flow, overdraft ----------------

    [Fact]
    public async Task Summaries_ReportInterestAndIncludeItInTheProjectedBalance()
    {
        var savings = await AddSavings("HYSA", 10_000m, 4.00m, null);
        var card = await AddCard("Visa", 2_000m, 10_000m, accrues: true, apr: 24.99m, postingDay: 10);
        var plainCard = await AddCard("Paid in full", 2_000m, 10_000m, accrues: false, apr: null, postingDay: null);

        var projection = Projection();
        var summaries = await projection.GetAllAccountProjectionSummariesAsync(365);
        var savingsInterest = InterestRows(await projection.GetAccountProjectionAsync(savings.Id, 365)).Sum(r => r.Amount);
        var cardInterest = InterestRows(await projection.GetAccountProjectionAsync(card.Id, 365)).Sum(r => r.Amount);

        Assert.True(savingsInterest > 300m);
        Assert.Equal(savingsInterest, summaries[savings.Id].ProjectedInterestEarned);
        Assert.Equal(0m, summaries[savings.Id].ProjectedInterestCharged);
        Assert.Equal(10_000m + savingsInterest, summaries[savings.Id].ProjectedBalance);
        Assert.Equal(-cardInterest, summaries[card.Id].ProjectedInterestCharged);
        Assert.Equal(0m, summaries[card.Id].ProjectedInterestEarned);
        Assert.Equal(10_000m - 2_000m + cardInterest, summaries[card.Id].ProjectedBalance);
        Assert.Equal(0m, summaries[plainCard.Id].ProjectedInterestCharged);
        Assert.Equal(8_000m, summaries[plainCard.Id].ProjectedBalance);
    }

    [Fact]
    public async Task ProjectedBalanceOnADate_IncludesPostedInterest()
    {
        var posting = PostingAhead(10);
        var savings = await AddSavings("HYSA", 10_000m, 4.00m, posting.Day);

        var projection = Projection();
        var before = await projection.GetProjectedBalanceAsync(savings.Id, posting.Date.AddDays(-1));
        var on = await projection.GetProjectedBalanceAsync(savings.Id, posting.Date);

        var r = DailyApy(4.00);
        Assert.Equal(10_000m, before);
        Assert.Equal(10_000m + Round2((decimal)(10_000 * (Math.Pow(1 + r, posting.DaysAccrued) - 1))), on);
    }

    [Fact]
    public async Task CashFlowAndAllAccounts_IncludeInterestRows()
    {
        var posting = PostingAhead(10);
        await AddSavings("HYSA", 10_000m, 4.00m, posting.Day);
        await AddCard("Visa", 1_000m, 5_000m, accrues: true, apr: 24.99m, postingDay: posting.Day);

        var projection = Projection();
        var cashFlow = InterestRows(await projection.GetCashFlowProjectionAsync(30));
        var all = InterestRows(await projection.GetAllAccountsProjectionAsync(30));

        Assert.Equal(2, cashFlow.Count);
        Assert.Contains(cashFlow, r => r.Amount > 0 && r.AccountName == "HYSA");
        Assert.Contains(cashFlow, r => r.Amount < 0 && r.AccountName == "Visa");
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task InterestCharge_CanPushACardOverItsLimit()
    {
        var posting = PostingAhead(10);
        var card = await AddCard("Maxed", 995m, 1_000m, accrues: true, apr: 24.99m, postingDay: posting.Day);

        var summary = (await Projection().GetAllAccountProjectionSummariesAsync(30))[card.Id];

        Assert.True(summary.WillOverdraft);
        Assert.Equal(posting.Date, summary.FirstOverdraftDate);
    }

    [Fact]
    public async Task InactiveAccount_DoesNotAccrue()
    {
        var savings = await AddSavings("Closed", 10_000m, 4.00m, null);
        savings.IsActive = false;
        await _unitOfWork.SaveChangesAsync();

        var summaries = await Projection().GetAllAccountProjectionSummariesAsync(365);
        Assert.False(summaries.ContainsKey(savings.Id));
    }

    // ---------------- Plans ----------------

    [Fact]
    public async Task PlanOverridesApy_OnlyThePlanProjectsInterest()
    {
        var savings = await AddSavings("Savings", 10_000m, null, null);
        var plan = new BudgetPlan { Name = "What-If", IsActive = true, CreatedDate = DateTime.UtcNow };
        await _unitOfWork.BudgetPlans.AddAsync(plan);
        await _unitOfWork.SaveChangesAsync();

        _context.SetPlanContext(plan.Id);
        var planContext = new PlanContextService();
        planContext.SetActivePlan(plan.Id, plan.Name);
        var accounts = new AccountService(_unitOfWork, planContext, _overlay);
        var merged = (SavingsAccount)(await accounts.GetAccountByIdAsync(savings.Id))!;
        merged.Apy = 5.00m;
        merged.InterestPostingDay = 1;
        await accounts.UpdateAccountAsync(merged);

        var planRows = InterestRows(await Projection(plan.Id).GetAccountProjectionAsync(savings.Id, 120));
        var realRows = InterestRows(await Projection().GetAccountProjectionAsync(savings.Id, 120));
        _context.SetPlanContext(null);
        var real = (SavingsAccount)(await _unitOfWork.Accounts.GetByIdNoTrackingAsync(savings.Id))!;

        Assert.NotEmpty(planRows);
        Assert.All(planRows, r => Assert.Equal(1, r.Date.Day));
        Assert.Empty(realRows);
        Assert.Null(real.Apy);
    }

    // ---------------- Helpers ----------------

    private async Task<Category> AddCategory()
    {
        var category = new Category { Name = "General", Color = "#000", IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();
        return category;
    }

    private async Task<SavingsAccount> AddSavings(string name, decimal balance, decimal? apy, int? postingDay)
    {
        var account = new SavingsAccount { Name = name, Balance = balance, Apy = apy, InterestPostingDay = postingDay, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<CheckingAccount> AddChecking(string name, decimal balance, decimal? apy, int? postingDay)
    {
        var account = new CheckingAccount { Name = name, Balance = balance, Apy = apy, InterestPostingDay = postingDay, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task<CreditCardAccount> AddCard(
        string name, decimal debt, decimal limit, bool accrues, decimal? apr, int? postingDay,
        int statementDay = 0, DateTime? promoEnd = null)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            CurrentBalance = debt,
            CreditLimit = limit,
            Balance = limit - debt,
            StatementDay = statementDay,
            PaymentDate = 15,
            AccruesInterest = accrues,
            Apr = apr,
            InterestPostingDay = postingDay,
            PromoAprEndDate = promoEnd,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        return account;
    }

    private async Task AddMonthlyExpense(int categoryId, int accountId, string name, decimal amount, DateTime start)
    {
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = name, Amount = amount, CategoryId = categoryId, PaymentAccountId = accountId,
            StartDate = start, Frequency = "Monthly", IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task AddOneTimeIncome(int categoryId, int accountId, string name, decimal amount, DateTime date)
    {
        await _unitOfWork.Incomes.AddAsync(new Income
        {
            Name = name, Amount = amount, CategoryId = categoryId, DepositAccountId = accountId,
            StartDate = date, Frequency = "", IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task AddOneTimeTransfer(int categoryId, int fromId, int toId, string name, decimal amount, DateTime date)
    {
        await _unitOfWork.Transfers.AddAsync(new Transfer
        {
            Name = name, Amount = amount, CategoryId = categoryId, FromAccountId = fromId, ToAccountId = toId,
            StartDate = date, Frequency = "", IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
    }
}
