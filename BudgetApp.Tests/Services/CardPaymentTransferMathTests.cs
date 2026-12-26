using BudgetApp.Application.Interfaces;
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
/// Credit-card payment transfers: dynamic amounts floor at $0 and fixed paydowns stop at the
/// card's remaining debt, with both sides of the transfer always carrying the same amount.
/// </summary>
public class CardPaymentTransferMathTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ProjectionService _projection;
    private readonly AccountService _accounts;

    public CardPaymentTransferMathTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _projection = new ProjectionService(_unitOfWork, new PlanContextService());
        _accounts = new AccountService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    private static DateTime Today => DateTime.UtcNow.Date;

    private async Task<int> CategoryAsync()
    {
        var category = new Category { Name = "Cards", Type = CategoryType.Fixed, Color = "#000", IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();
        return category.Id;
    }

    private async Task<CheckingAccount> CheckingAsync(decimal balance = 5000m) =>
        (CheckingAccount)await _accounts.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = balance });

    private async Task<CreditCardAccount> CardAsync(
        decimal debt, decimal statement = 0m, decimal limit = 5000m, int statementDay = 1) =>
        (CreditCardAccount)await _accounts.CreateAccountAsync(new CreditCardAccount
        {
            Name = "X1 Card",
            Balance = limit - debt,
            CreditLimit = limit,
            CurrentBalance = debt,
            StatementBalance = statement,
            StatementDay = statementDay,
            PaymentDate = 15
        });

    private async Task<Transfer> TransferAsync(
        int categoryId, int fromId, int toId, DateTime start, string frequency,
        decimal amount = 0m, bool dynamic = false, string? dynamicType = null)
    {
        var transfer = new Transfer
        {
            Name = "Card payment",
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = start,
            Frequency = frequency,
            IsActive = true,
            UseDynamicAmount = dynamic,
            DynamicAmountType = dynamicType
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    private async Task<List<ProjectionItem>> TransferRowsAsync(int accountId, int daysAhead) =>
        (await _projection.GetAccountProjectionAsync(accountId, daysAhead))
            .Where(r => r.Type == "Transfer")
            .OrderBy(r => r.Date)
            .ToList();

    // ---- 1. Dynamic payments floor at $0 ----

    [Fact]
    public async Task CardInCredit_DynamicCurrentBalancePayment_IsZeroOnBothSides_AndNeverReversesMoney()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: -200m);
        await TransferAsync(category, checking.Id, card.Id, Today.AddDays(10), "", dynamic: true, dynamicType: "CurrentBalance");

        var bank = Assert.Single(await TransferRowsAsync(checking.Id, 30));
        var cardSide = Assert.Single(await TransferRowsAsync(card.Id, 30));

        Assert.Equal(0m, bank.Amount);
        Assert.Equal(0m, cardSide.Amount);
        Assert.Equal(5000m, bank.RunningBalance);
        Assert.Equal(-200m, cardSide.CurrentDebt);
    }

    [Fact]
    public async Task CardInCredit_DynamicStatementBalancePayment_IsZeroOnBothSides()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        // Statement closes 20 days out, after the payment, so the stored (negative) statement balance is what the payment sees.
        var card = await CardAsync(debt: -150m, statement: -150m, statementDay: Today.AddDays(20).Day);
        await TransferAsync(category, checking.Id, card.Id, Today.AddDays(3), "", dynamic: true, dynamicType: "StatementBalance");

        var bank = Assert.Single(await TransferRowsAsync(checking.Id, 30));
        var cardSide = Assert.Single(await TransferRowsAsync(card.Id, 30));

        Assert.Equal(0m, bank.Amount);
        Assert.Equal(0m, cardSide.Amount);
    }

    [Fact]
    public async Task CardWithDebt_DynamicPayment_StillPaysFullBalance()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 640m);
        await TransferAsync(category, checking.Id, card.Id, Today.AddDays(5), "", dynamic: true, dynamicType: "CurrentBalance");

        Assert.Equal(-640m, Assert.Single(await TransferRowsAsync(checking.Id, 30)).Amount);
        Assert.Equal(640m, Assert.Single(await TransferRowsAsync(card.Id, 30)).Amount);
    }

    [Fact]
    public async Task DynamicPayment_WhenZeroOnBothSides_IsNotRecalculatedForThePairedSide()
    {
        // A $0 first side must not let the paired side recompute later in the walk, after a charge
        // posted between the two sides would have changed the debt it sees.
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: -50m);
        var payDay = Today.AddDays(5);
        await TransferAsync(category, checking.Id, card.Id, payDay, "", dynamic: true, dynamicType: "CurrentBalance");
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Charge",
            Amount = 300m,
            CategoryId = category,
            PaymentAccountId = card.Id,
            StartDate = payDay,
            Frequency = "",
            ExpenseType = "Fixed",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        var bank = Assert.Single(await TransferRowsAsync(checking.Id, 30));
        var cardSide = Assert.Single(await TransferRowsAsync(card.Id, 30));

        Assert.Equal(-cardSide.Amount, bank.Amount);
    }

    // ---- 2. Fixed paydowns cap at the remaining debt ----

    [Fact]
    public async Task FixedPaydown_StopsAtPayoff_WithFinalPartialPayment_OnBothSides()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 500m);
        await TransferAsync(category, checking.Id, card.Id, Today.AddDays(1), "Monthly", amount: 184m);

        var bank = await TransferRowsAsync(checking.Id, 130);
        var cardSide = await TransferRowsAsync(card.Id, 130);

        Assert.Equal(5, bank.Count);
        Assert.Equal(new[] { -184m, -184m, -132m, 0m, 0m }, bank.Select(r => r.Amount));
        Assert.Equal(new[] { 184m, 184m, 132m, 0m, 0m }, cardSide.Select(r => r.Amount));
        Assert.Equal(new[] { 316m, 132m, 0m, 0m, 0m }, cardSide.Select(r => r.CurrentDebt!.Value));
        Assert.All(cardSide, r => Assert.True(r.CurrentDebt >= 0m));
        Assert.Equal(5000m - 500m, bank[^1].RunningBalance);
    }

    [Fact]
    public async Task FixedPaydown_NeverPushesAvailableCreditAboveTheLimit()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 500m, limit: 5000m);
        await TransferAsync(category, checking.Id, card.Id, Today.AddDays(1), "Monthly", amount: 184m);

        var summaries = await _projection.GetAllAccountProjectionSummariesAsync(130);

        Assert.Equal(5000m, summaries[card.Id].ProjectedBalance);
        Assert.Equal(4500m, summaries[checking.Id].ProjectedBalance);
    }

    [Fact]
    public async Task FixedPaydown_ResumesWhenNewChargesRaiseTheDebt()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 100m);
        var firstOfNextMonth = new DateTime(Today.Year, Today.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Groceries on card",
            Amount = 60m,
            CategoryId = category,
            PaymentAccountId = card.Id,
            StartDate = firstOfNextMonth,
            Frequency = "Monthly",
            ExpenseType = "Fixed",
            IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();
        await TransferAsync(category, checking.Id, card.Id, firstOfNextMonth.AddDays(9), "Monthly", amount: 184m);

        var payments = (await TransferRowsAsync(card.Id, 90)).Take(2).ToList();

        Assert.Equal(160m, payments[0].Amount);
        Assert.Equal(60m, payments[1].Amount);
        Assert.Equal(0m, payments[1].CurrentDebt);
    }

    [Fact]
    public async Task FixedTransferIntoCheckingOrSavings_IsNotCapped()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var savings = (SavingsAccount)await _accounts.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 0m });
        await TransferAsync(category, checking.Id, savings.Id, Today.AddDays(1), "Monthly", amount: 250m);

        var savingsRows = await TransferRowsAsync(savings.Id, 130);

        Assert.Equal(5, savingsRows.Count);
        Assert.All(savingsRows, r => Assert.Equal(250m, r.Amount));
    }

    [Fact]
    public async Task FixedPaydown_AlreadyOverpaidCard_ProjectsZero()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: -75m);
        await TransferAsync(category, checking.Id, card.Id, Today.AddDays(1), "Monthly", amount: 184m);

        var bank = await TransferRowsAsync(checking.Id, 60);

        Assert.NotEmpty(bank);
        Assert.All(bank, r => Assert.Equal(0m, r.Amount));
        Assert.All(await TransferRowsAsync(card.Id, 60), r => Assert.Equal(0m, r.Amount));
    }

    // ---- Locked occurrences are still honored ----

    [Fact]
    public async Task FixedPaydown_LockedBankSide_KeepsLockedAmount_WhileCardSideStaysCapped()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 100m);
        var payDay = Today.AddDays(1);
        var transfer = await TransferAsync(category, checking.Id, card.Id, payDay, "Monthly", amount: 184m);
        await _projection.LockProjectedAmountAsync("Transfer", transfer.Id, payDay, checking.Id, 184m);

        var bank = (await TransferRowsAsync(checking.Id, 10)).First();
        var cardSide = (await TransferRowsAsync(card.Id, 10)).First();

        Assert.Equal(-184m, bank.Amount);
        Assert.True(bank.IsLocked);
        Assert.Equal(100m, cardSide.Amount);
        Assert.False(cardSide.IsLocked);
    }

    [Fact]
    public async Task FixedPaydown_LockedCardSide_KeepsLockedAmount_AndLaterPaymentsStopAtZero()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 100m);
        var payDay = Today.AddDays(1);
        var transfer = await TransferAsync(category, checking.Id, card.Id, payDay, "Monthly", amount: 184m);
        await _projection.LockProjectedAmountAsync("Transfer", transfer.Id, payDay, card.Id, 184m);

        var bank = await TransferRowsAsync(checking.Id, 60);
        var cardSide = await TransferRowsAsync(card.Id, 60);

        Assert.Equal(184m, cardSide[0].Amount);
        Assert.True(cardSide[0].IsLocked);
        Assert.Equal(-100m, bank[0].Amount);
        Assert.Equal(-84m, cardSide[0].CurrentDebt);
        Assert.Equal(0m, bank[1].Amount);
        Assert.Equal(0m, cardSide[1].Amount);
    }

    [Fact]
    public async Task FixedPaydown_SkippedOneSide_OnlyOtherSideIsEmitted_AtCappedAmount()
    {
        var category = await CategoryAsync();
        var checking = await CheckingAsync(5000m);
        var card = await CardAsync(debt: 100m);
        var payDay = Today.AddDays(1);
        var transfer = await TransferAsync(category, checking.Id, card.Id, payDay, "Monthly", amount: 184m);
        await _projection.SkipProjectedItemAsync("Transfer", transfer.Id, payDay, checking.Id);

        Assert.DoesNotContain(await TransferRowsAsync(checking.Id, 10), r => r.Date.Date == payDay);
        Assert.Equal(100m, (await TransferRowsAsync(card.Id, 10)).First().Amount);
    }
}
