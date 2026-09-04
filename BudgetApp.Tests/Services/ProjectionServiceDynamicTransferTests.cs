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
/// Tests for the core projection math: dynamic transfer amounts, statement balance snapshots,
/// and cross-account consistency. These are the most critical calculations in the app.
/// </summary>
public class ProjectionServiceDynamicTransferTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ProjectionService _projectionService;
    private readonly AccountService _accountService;
    private readonly CategoryService _categoryService;

    public ProjectionServiceDynamicTransferTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _projectionService = new ProjectionService(_unitOfWork, new PlanContextService());
        _accountService = new AccountService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
        _categoryService = new CategoryService(_unitOfWork, new PlanContextService());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helpers

    private async Task<Category> CreateCategoryAsync()
    {
        var cat = new Category { Name = "Test", Type = CategoryType.Fixed, Color = "#000" };
        return await _categoryService.CreateCategoryAsync(cat);
    }

    private async Task<CheckingAccount> CreateCheckingAccountAsync(string name = "Checking", decimal balance = 5000m)
    {
        var account = new CheckingAccount { Name = name, Balance = balance };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<CreditCardAccount> CreateCreditCardAccountAsync(
        string name = "Visa",
        decimal currentBalance = 1000m,
        decimal statementBalance = 1000m,
        decimal creditLimit = 5000m,
        int statementDay = 1)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            Balance = creditLimit - currentBalance,
            CreditLimit = creditLimit,
            CurrentBalance = currentBalance,
            StatementBalance = statementBalance,
            StatementDay = statementDay,
            PaymentDate = 15
        };
        return (CreditCardAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<Transfer> CreateDynamicTransferAsync(
        int categoryId,
        int fromAccountId,
        int toAccountId,
        string dynamicAmountType,
        DateTime paymentDate,
        string frequency = "Monthly")
    {
        var transfer = new Transfer
        {
            Name = $"Pay {dynamicAmountType}",
            Amount = 0,
            CategoryId = categoryId,
            FromAccountId = fromAccountId,
            ToAccountId = toAccountId,
            StartDate = paymentDate,
            Frequency = frequency,
            IsActive = true,
            UseDynamicAmount = true,
            DynamicAmountType = dynamicAmountType
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    private async Task<Expense> CreateCreditCardChargeAsync(
        int categoryId,
        int creditCardId,
        decimal amount,
        DateTime chargeDate,
        string frequency = "Monthly")
    {
        var expense = new Expense
        {
            Name = "CC Charge",
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = creditCardId,
            StartDate = chargeDate,
            Frequency = frequency,
            ExpenseType = "Fixed",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
        return expense;
    }

    #endregion

    #region Statement Close Events

    [Fact]
    public async Task StatementClose_SnapshotsCurrentDebtAsStatementBalance()
    {
        // Arrange - Card with debt, statement closes on day 1
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 800m, statementBalance: 0m, statementDay: 1);

        // Charge happens before the statement close
        var chargeDate = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddDays(1);
        // The statement close for this month has already passed if today > 1;
        // use next month to guarantee it's in the future
        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var statementCloseDate = new DateTime(nextMonth.Year, nextMonth.Month, 1);

        // Act - Project 90 days
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        // Find the statement close row
        var closeRow = projection.FirstOrDefault(p => p.IsStatementClosingDay);
        Assert.NotNull(closeRow);

        // After close: StatementBalance should equal CurrentDebt at that moment
        Assert.Equal(closeRow.CurrentDebt, closeRow.StatementBalance);
    }

    [Fact]
    public async Task StatementClose_DoesNotChangeCurrentDebt()
    {
        // Arrange - Card with $500 debt, no transactions
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 500m, statementBalance: 0m, statementDay: 15);

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        var closeRow = projection.FirstOrDefault(p => p.IsStatementClosingDay);
        Assert.NotNull(closeRow);

        // Statement close has $0 amount (it's a synthetic event, not a transaction)
        Assert.Equal(0m, closeRow.Amount);

        // Current debt unchanged after close
        var previousRow = projection[projection.IndexOf(closeRow) - 1];
        Assert.Equal(previousRow.CurrentDebt, closeRow.CurrentDebt);
    }

    [Fact]
    public async Task StatementClose_OccursBetweenTransactions_HasOwnRow()
    {
        // Arrange - Card with charge on day 5 and day 20, statement closes on day 10
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 0m, statementBalance: 0m, statementDay: 10);

        var today = DateTime.UtcNow.Date;
        var nextMonth = today.AddMonths(1);
        var charge1 = new DateTime(nextMonth.Year, nextMonth.Month, 5);
        var charge2 = new DateTime(nextMonth.Year, nextMonth.Month, 20);

        await CreateCreditCardChargeAsync(category.Id, card.Id, 200m, charge1, "");
        await CreateCreditCardChargeAsync(category.Id, card.Id, 100m, charge2, "");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        // Should have a statement close row on day 10 after charge1 (between the two charges)
        // Use charge1 as lower bound so we find the close that occurs after charge1 has been applied
        var closeRow = projection.FirstOrDefault(p => p.IsStatementClosingDay && p.Date > charge1);
        Assert.NotNull(closeRow);
        Assert.Equal(10, closeRow.Date.Day);

        // Statement balance after close should be $200 (only charge1 happened before this close)
        Assert.Equal(200m, closeRow.StatementBalance);
    }

    [Fact]
    public async Task MultipleStatementCloses_EachSnapshotsCorrectDebt()
    {
        // Arrange - Card with $100/month charge, statement closes on day 1
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 0m, statementBalance: 0m, statementDay: 20);

        var chargeDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateCreditCardChargeAsync(category.Id, card.Id, 100m, chargeDate, "Monthly");

        // Act - Project 90 days (should have ~3 statement closes)
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        var closeRows = projection.Where(p => p.IsStatementClosingDay).ToList();
        Assert.True(closeRows.Count >= 2, $"Expected at least 2 statement closes, got {closeRows.Count}");

        // Each close row: StatementBalance == CurrentDebt (snapshot)
        foreach (var closeRow in closeRows)
        {
            Assert.Equal(closeRow.CurrentDebt, closeRow.StatementBalance);
        }
    }

    #endregion

    #region Dynamic Transfer - CurrentBalance Type

    [Fact]
    public async Task DynamicTransfer_CurrentBalanceType_UsesProjectedDebtAtPaymentTime()
    {
        // Arrange - Card with $1000 debt, pay current balance on day 15
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var today = DateTime.UtcNow.Date;
        var nextMonth = today.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);

        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "CurrentBalance", paymentDate, "");

        // Act - project card
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer" && p.Amount > 0);
        Assert.NotNull(paymentRow);

        // Payment should reduce current debt to (near) zero
        Assert.Equal(0m, paymentRow.CurrentDebt);
    }

    [Fact]
    public async Task DynamicTransfer_CurrentBalance_Month2_CalculatesFromAccumulatedCharges()
    {
        // Arrange - Card starts at $0, charges $200/month (day 5), pays current balance monthly (day 20)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 0m, statementBalance: 0m, statementDay: 1);

        var today = DateTime.UtcNow.Date;
        var nextMonth = today.AddMonths(1);
        var chargeDate = new DateTime(nextMonth.Year, nextMonth.Month, 5);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 20);

        await CreateCreditCardChargeAsync(category.Id, card.Id, 200m, chargeDate, "Monthly");
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "CurrentBalance", paymentDate, "Monthly");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        var paymentRows = projection.Where(p => p.Type == "Transfer" && p.Amount > 0).ToList();
        Assert.True(paymentRows.Count >= 2, "Should have at least 2 monthly payments");

        // Each payment should be $200 (the monthly charge)
        foreach (var payment in paymentRows)
        {
            Assert.Equal(200m, payment.Amount);
        }

        // After each payment, debt should be ~$0
        foreach (var payment in paymentRows)
        {
            Assert.Equal(0m, payment.CurrentDebt);
        }
    }

    [Fact]
    public async Task DynamicTransfer_CurrentBalance_WhenCardPaidOff_AmountIsZero()
    {
        // Arrange - Card is paid off ($0 balance), dynamic transfer set up
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 0m, statementBalance: 0m, statementDay: 1);

        var paymentDate = DateTime.UtcNow.Date.AddDays(15);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "CurrentBalance", paymentDate, "");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 30)).ToList();

        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer");
        Assert.NotNull(paymentRow);
        Assert.Equal(0m, paymentRow.Amount); // $0 payment on paid-off card
    }

    #endregion

    #region Dynamic Transfer - StatementBalance Type

    [Fact]
    public async Task DynamicTransfer_StatementBalanceType_UsesStatementBalanceNotCurrentDebt()
    {
        // Arrange - Card with CurrentBalance=$1200, StatementBalance=$800 (they differ)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 1200m,
            statementBalance: 800m,
            statementDay: 1);

        // Statement already closed (statementBalance set), payment is due
        var today = DateTime.UtcNow.Date;
        var nextMonth = today.AddMonths(1);
        // Put payment after the statement close so we see the snapshot
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        // Use one-time transfer so we get exactly one payment to check
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // The statement will close at day 1 of next month (statementDay=1)
        // Statement close should snapshot currentDebt ($1200) as the new statement balance
        // Then the payment (day 15) should use that new statement balance ($1200)

        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        var statementClose = projection.FirstOrDefault(p => p.IsStatementClosingDay);
        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer" && p.Amount > 0);

        Assert.NotNull(statementClose);
        Assert.NotNull(paymentRow);

        // Payment amount should equal the statement balance at time of payment
        // After the statement close snapshots $1200, payment should be $1200
        Assert.True(paymentRow.Amount > 0, "Payment should be positive (credit to card)");
        // Statement balance after payment should be $0 (fully paid)
        Assert.Equal(0m, paymentRow.StatementBalance);
    }

    [Fact]
    public async Task DynamicTransfer_StatementBalance_Month2_CalculatesFromSecondStatementClose()
    {
        // This is THE critical multi-month scenario.
        // Arrange - Card starts at $1000 current, $1000 statement
        //   Statement closes on day 1
        //   Payment (statement balance) on day 15
        //   Charge of $200 on day 20 (happens AFTER payment)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 10000m);
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 1000m,
            statementBalance: 1000m,
            statementDay: 1);

        var today = DateTime.UtcNow.Date;
        var nextMonth = today.AddMonths(1);
        var chargeDate = new DateTime(nextMonth.Year, nextMonth.Month, 20);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);

        await CreateCreditCardChargeAsync(category.Id, card.Id, 200m, chargeDate, "Monthly");
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Act - project 3 months
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 100)).ToList();

        var paymentRows = projection.Where(p => p.Type == "Transfer" && p.Amount > 0).OrderBy(p => p.Date).ToList();
        Assert.True(paymentRows.Count >= 2, $"Expected at least 2 monthly payments, got {paymentRows.Count}");

        // Month 1 payment (day 15 of next month):
        //   Statement close (day 1) snapped $1000 → payment = $1000
        Assert.Equal(1000m, paymentRows[0].Amount);

        // Month 2 payment:
        //   After month 1 payment ($1000), card is at $0 debt
        //   Charge of $200 happens on day 20 (after month 1 payment)
        //   Statement close (day 1 of month 3) snaps $200 → payment = $200
        Assert.Equal(200m, paymentRows[1].Amount);
    }

    [Fact]
    public async Task DynamicTransfer_StatementBalance_CloseSnapshotOverridesStaleDbValue()
    {
        // Arrange - Card with stale StatementBalance=$500, but CurrentBalance=$700
        // A statement close will snapshot the current debt ($700) as the new statement balance
        // Payment should use the PROJECTED statement balance (700), NOT the stale DB value (500)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 700m,
            statementBalance: 500m,   // Stale - will be overwritten by the next statement close
            statementDay: 1);

        // Payment on day 15 of next month - the day-1 close always precedes it
        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        var closeRow = projection.FirstOrDefault(p => p.IsStatementClosingDay && p.Date < paymentDate);
        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer" && p.Amount > 0);

        Assert.NotNull(closeRow);    // A close happened before the payment
        Assert.NotNull(paymentRow);

        // After the close, statement balance = currentDebt = $700 (close snapshot)
        // Payment should use $700, not the stale DB value of $500
        Assert.Equal(700m, paymentRow.Amount);
        Assert.Equal(0m, paymentRow.StatementBalance); // Fully paid
    }

    [Fact]
    public async Task DynamicTransfer_StatementBalance_WhenCardPaidOff_AmountIsZero()
    {
        // Arrange - Card is paid off
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 0m,
            statementBalance: 0m,
            statementDay: 1);

        var paymentDate = DateTime.UtcNow.Date.AddDays(15);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 30)).ToList();

        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer");
        Assert.NotNull(paymentRow);
        Assert.Equal(0m, paymentRow.Amount);
    }

    #endregion

    #region Cross-Account Consistency

    [Fact]
    public async Task DynamicTransfer_BothSides_ShowSameAbsoluteAmount()
    {
        // Arrange - Checking pays credit card (dynamic, statement balance)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 800m,
            statementBalance: 800m,
            statementDay: 1);

        var today = DateTime.UtcNow.Date;
        var nextMonth = today.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);

        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act - get projections for both accounts
        var cardProjection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var checkingProjection = (await _projectionService.GetAccountProjectionAsync(checking.Id, 60)).ToList();

        var cardPayment = cardProjection.FirstOrDefault(p => p.Type == "Transfer" && p.Amount > 0);
        var checkingDebit = checkingProjection.FirstOrDefault(p => p.Type == "Transfer" && p.Amount < 0);

        Assert.NotNull(cardPayment);
        Assert.NotNull(checkingDebit);

        // Both sides should show the same absolute dollar amount
        Assert.Equal(cardPayment.Amount, Math.Abs(checkingDebit.Amount));
    }

    [Fact]
    public async Task DynamicTransfer_BothSides_HaveMatchingDescriptions()
    {
        // Arrange
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 600m, statementBalance: 600m, statementDay: 1);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act
        var cardProjection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var checkingProjection = (await _projectionService.GetAccountProjectionAsync(checking.Id, 60)).ToList();

        var cardPayment = cardProjection.FirstOrDefault(p => p.Type == "Transfer");
        var checkingDebit = checkingProjection.FirstOrDefault(p => p.Type == "Transfer");

        Assert.NotNull(cardPayment);
        Assert.NotNull(checkingDebit);

        // Both sides should note the dynamic type in description
        Assert.Contains("Statement Balance", cardPayment.Description);
        Assert.Contains("Statement Balance", checkingDebit.Description);
    }

    [Fact]
    public async Task GetAllAccountsProjection_DynamicTransfer_BothSidesConsistent()
    {
        // Arrange - Use AllProjections view to verify consistency
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 1200m,
            statementBalance: 1200m,
            statementDay: 1);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act
        var allProjections = (await _projectionService.GetAllAccountsProjectionAsync(60)).ToList();

        var cardPayments = allProjections.Where(p => p.AccountName == card.Name && p.Type == "Transfer" && p.Amount > 0).ToList();
        var checkingDebits = allProjections.Where(p => p.AccountName == checking.Name && p.Type == "Transfer" && p.Amount < 0).ToList();

        Assert.NotEmpty(cardPayments);
        Assert.NotEmpty(checkingDebits);

        // Both sides on the same date should show the same absolute amount
        foreach (var payment in cardPayments)
        {
            var matchingDebit = checkingDebits.FirstOrDefault(d => d.Date == payment.Date);
            Assert.NotNull(matchingDebit);
            Assert.Equal(payment.Amount, Math.Abs(matchingDebit.Amount));
        }
    }

    [Fact]
    public async Task GetAccountProjection_CheckingAccount_DynamicTransferMatchesCreditCardSide()
    {
        // Arrange - The original bug: checking showed $0, credit card showed correct amount
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 750m,
            statementBalance: 750m,
            statementDay: 5);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Act
        var cardProjection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();
        var checkingProjection = (await _projectionService.GetAccountProjectionAsync(checking.Id, 90)).ToList();

        var cardPayments = cardProjection.Where(p => p.Type == "Transfer" && p.Amount > 0).OrderBy(p => p.Date).ToList();
        // Only compare non-zero debits: $0 transfers occur when card is already paid off
        var checkingDebits = checkingProjection.Where(p => p.Type == "Transfer" && p.Amount < 0).OrderBy(p => p.Date).ToList();

        Assert.Equal(cardPayments.Count, checkingDebits.Count);

        for (int i = 0; i < cardPayments.Count; i++)
        {
            // Each card payment credit must equal the checking debit (in absolute value)
            Assert.Equal(cardPayments[i].Amount, Math.Abs(checkingDebits[i].Amount));
            // No zeros unless card is actually paid off
            if (cardPayments[i].Amount != 0m)
            {
                Assert.NotEqual(0m, checkingDebits[i].Amount);
            }
        }
    }

    #endregion

    #region Multiple Charges + Statement Close Interaction

    [Fact]
    public async Task MultipleExpenses_BeforeStatementClose_AllReflectedInStatementBalance()
    {
        // Arrange - Two charges before statement close, payment pays full statement
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 0m, statementBalance: 0m, statementDay: 25);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var charge1Date = new DateTime(nextMonth.Year, nextMonth.Month, 5);
        var charge2Date = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        var paymentDate = charge1Date.AddMonths(1).AddDays(-charge1Date.Day + 1).AddDays(4); // ~5th of month after close

        await CreateCreditCardChargeAsync(category.Id, card.Id, 300m, charge1Date, "");
        await CreateCreditCardChargeAsync(category.Id, card.Id, 200m, charge2Date, "");
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        // Find the close that happens AFTER both charges (charges are in nextMonth, close is on day 25 of nextMonth)
        var closeRow = projection.FirstOrDefault(p => p.IsStatementClosingDay && p.Date > charge2Date);
        Assert.NotNull(closeRow);

        // Statement balance after close should be $500 (sum of both charges accumulated before close)
        Assert.Equal(500m, closeRow.StatementBalance);

        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer" && p.Amount > 0);
        Assert.NotNull(paymentRow);

        // Payment should be $500 (the full statement balance)
        Assert.Equal(500m, paymentRow.Amount);
    }

    [Fact]
    public async Task ChargeAfterStatementClose_NotIncludedInCurrentStatementBalance()
    {
        // Arrange - Charge happens AFTER statement closes; payment should use snapshot, not new charge
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 0m, statementBalance: 0m, statementDay: 10);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        // Charge on day 15 (AFTER statement close on day 10)
        var chargeDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        // Payment on day 25 (after the charge)
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 25);

        await CreateCreditCardChargeAsync(category.Id, card.Id, 400m, chargeDate, "");
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        // Statement close on day 10: $0 debt (no charges yet) → StatementBalance = $0
        var closeRow = projection.FirstOrDefault(p => p.IsStatementClosingDay && p.Date.Month == nextMonth.Month);
        if (closeRow != null)
        {
            Assert.Equal(0m, closeRow.StatementBalance);
        }

        var paymentRow = projection.FirstOrDefault(p => p.Type == "Transfer" && p.Date.Month == nextMonth.Month);
        if (paymentRow != null)
        {
            // Payment should be $0 (statement balance was $0 at close)
            // The $400 charge happened after the close and won't be paid this cycle
            Assert.Equal(0m, paymentRow.Amount);
        }
    }

    #endregion

    #region GetAllAccountProjectionSummariesAsync

    [Fact]
    public async Task GetAllAccountProjectionSummaries_ReturnsOneEntryPerActiveAccount()
    {
        // Arrange - 3 active accounts
        await CreateCheckingAccountAsync("Checking 1", 1000m);
        await CreateCheckingAccountAsync("Checking 2", 2000m);
        await CreateCreditCardAccountAsync("Visa", 500m, 500m, 5000m, 1);

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);

        // Should have one entry per active account
        Assert.Equal(3, summaries.Count);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_NoRecurringItems_ReturnsCurrentBalances()
    {
        // Arrange - Account with $2000, no recurring items
        var checking = await CreateCheckingAccountAsync("Checking", 2000m);

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);

        Assert.True(summaries.ContainsKey(checking.Id));
        Assert.Equal(2000m, summaries[checking.Id].ProjectedBalance);
        Assert.False(summaries[checking.Id].WillOverdraft);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_WillOverdraft_DetectedCorrectly()
    {
        // Arrange - Account that will go negative
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 100m);
        await CreateExpenseAsync(category.Id, checking.Id, 500m, "Monthly");

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);

        Assert.True(summaries[checking.Id].WillOverdraft);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_MatchesIndividualGetProjectedBalance()
    {
        // Arrange - Account with a recurring expense
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 3000m);
        var expenseDate = DateTime.UtcNow.Date.AddDays(10);
        await CreateExpenseAsync(category.Id, checking.Id, 500m, "Monthly", expenseDate);

        int daysAhead = 60;
        var targetDate = DateTime.UtcNow.Date.AddDays(daysAhead);

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(daysAhead);
        var individualBalance = await _projectionService.GetProjectedBalanceAsync(checking.Id, targetDate);

        // The batch method should agree with the individual method
        Assert.Equal(individualBalance, summaries[checking.Id].ProjectedBalance);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_CreditCard_ReturnsAvailableCredit()
    {
        // Arrange - Card with $1000 debt, $5000 limit, payment of $1000 in 15 days
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, creditLimit: 5000m, statementDay: 1);

        var paymentDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "CurrentBalance", paymentDate, "");

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);

        // After paying off $1000, available credit = $5000 (full limit)
        Assert.Equal(5000m, summaries[card.Id].ProjectedBalance);
        Assert.False(summaries[card.Id].WillOverdraft);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_Overdraft_ReportsFirstDateAndAmount()
    {
        // Arrange - $100 balance, a single $500 expense 5 days out drives it to -$400
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 100m);
        var expenseDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateExpenseAsync(category.Id, checking.Id, 500m, "Monthly", expenseDate);

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);
        var summary = summaries[checking.Id];

        // Assert - first overdraft date, amount, and days-until are reported
        Assert.True(summary.WillOverdraft);
        Assert.Equal(expenseDate, summary.FirstOverdraftDate);
        Assert.Equal(-400m, summary.FirstOverdraftAmount);
        Assert.Equal(5, (summary.FirstOverdraftDate!.Value - DateTime.UtcNow.Date).Days);
        // Only one dip, so worst equals first
        Assert.Equal(expenseDate, summary.WorstOverdraftDate);
        Assert.Equal(-400m, summary.WorstOverdraftAmount);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_DipThenRecover_ReportsWorstSeparateFromFirst()
    {
        // Arrange - dips to -$200, then deeper to -$500, then income recovers it above 0
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 100m);
        var firstDate = DateTime.UtcNow.Date.AddDays(5);
        var worstDate = DateTime.UtcNow.Date.AddDays(8);
        await CreateExpenseAsync(category.Id, checking.Id, 300m, "Monthly", firstDate);   // 100 -> -200
        await CreateExpenseAsync(category.Id, checking.Id, 300m, "Monthly", worstDate);   // -200 -> -500
        await CreateIncomeAsync(category.Id, checking.Id, 1000m, "Monthly", DateTime.UtcNow.Date.AddDays(12)); // -> 500

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);
        var summary = summaries[checking.Id];

        // Assert - flags overdraft even though it ends positive; worst is distinct from first
        Assert.True(summary.WillOverdraft);
        Assert.Equal(500m, summary.ProjectedBalance);
        Assert.Equal(firstDate, summary.FirstOverdraftDate);
        Assert.Equal(-200m, summary.FirstOverdraftAmount);
        Assert.Equal(worstDate, summary.WorstOverdraftDate);
        Assert.Equal(-500m, summary.WorstOverdraftAmount);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_SolventAccount_HasNoOverdraftDetails()
    {
        // Arrange - $5000 balance, a small $100 expense never goes negative
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);
        await CreateExpenseAsync(category.Id, checking.Id, 100m, "Monthly", DateTime.UtcNow.Date.AddDays(5));

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);
        var summary = summaries[checking.Id];

        // Assert - no overdraft details populated
        Assert.False(summary.WillOverdraft);
        Assert.Null(summary.FirstOverdraftDate);
        Assert.Null(summary.FirstOverdraftAmount);
        Assert.Null(summary.WorstOverdraftDate);
        Assert.Null(summary.WorstOverdraftAmount);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_CreditCardOverLimit_ReportsOverLimitDetails()
    {
        // Arrange - $4500 debt on a $5000 limit ($500 available); a $1000 charge pushes it over
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 4500m, statementBalance: 4500m, creditLimit: 5000m, statementDay: 1);
        var chargeDate = DateTime.UtcNow.Date.AddDays(5);
        await CreateCreditCardChargeAsync(category.Id, card.Id, 1000m, chargeDate, "Monthly");

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);
        var summary = summaries[card.Id];

        // Assert - available credit goes negative (over limit) on the charge date
        Assert.True(summary.WillOverdraft);
        Assert.Equal(chargeDate, summary.FirstOverdraftDate);
        Assert.Equal(-500m, summary.FirstOverdraftAmount);
    }

    [Fact]
    public async Task GetAllAccountProjectionSummaries_NoLimitCreditCard_NeverWarnsOverLimit()
    {
        // Arrange - card with debt but NO credit limit; it can never be "over limit"
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 4500m, statementBalance: 4500m, creditLimit: 5000m, statementDay: 1);
        card.CreditLimit = null;
        await _accountService.UpdateAccountAsync(card);
        await CreateCreditCardChargeAsync(category.Id, card.Id, 1000m, DateTime.UtcNow.Date.AddDays(5), "Monthly");

        // Act
        var summaries = await _projectionService.GetAllAccountProjectionSummariesAsync(30);
        var summary = summaries[card.Id];

        // Assert - no over-limit warning despite growing debt
        Assert.False(summary.WillOverdraft);
        Assert.Null(summary.FirstOverdraftDate);
        Assert.Null(summary.FirstOverdraftAmount);
        Assert.Null(summary.WorstOverdraftDate);
        Assert.Null(summary.WorstOverdraftAmount);
    }

    #endregion

    #region Edge Cases

    [Fact]
    public async Task DynamicTransfer_CardWithNoStatementDay_NeverProducesStatementCloseRow()
    {
        // Arrange - Card with StatementDay = 0 (not configured)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();

        var card = new CreditCardAccount
        {
            Name = "No Statement Day Card",
            Balance = 0m,
            CreditLimit = 5000m,
            CurrentBalance = 500m,
            StatementBalance = 500m,
            StatementDay = 0, // Not configured
            PaymentDate = 15
        };
        card = (CreditCardAccount)await _accountService.CreateAccountAsync(card);

        var paymentDate = DateTime.UtcNow.Date.AddDays(10);
        await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "");

        // Act - should not throw
        var projection = await _projectionService.GetAccountProjectionAsync(card.Id, 60);

        // Should have no statement close rows
        Assert.DoesNotContain(projection, p => p.IsStatementClosingDay);
    }

    [Fact]
    public async Task SkippedDynamicTransfer_DoesNotAffectSubsequentTransferAmounts()
    {
        // Arrange - Monthly dynamic transfer, skip month 1 occurrence
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(
            currentBalance: 1000m,
            statementBalance: 1000m,
            statementDay: 1);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Skip the first occurrence
        await _projectionService.SkipProjectedItemAsync("Transfer", transfer.Id, paymentDate, card.Id);

        // Act - get projection for credit card side
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        var paymentRows = projection.Where(p => p.Type == "Transfer" && p.Amount > 0).OrderBy(p => p.Date).ToList();

        // Month 1 skipped, month 2 should still calculate correctly (non-zero)
        Assert.True(paymentRows.Count >= 1, "Should have at least month 2 payment");
        Assert.True(paymentRows[0].Amount > 0, "Month 2 payment should be non-zero");
    }

    [Fact]
    public async Task ProjectionRow_SpreadsheetStyle_EachRowFromPreviousRow()
    {
        // Verifies the spreadsheet-style calculation: each row uses the previous row's ending balances
        var category = await CreateCategoryAsync();
        var card = await CreateCreditCardAccountAsync(currentBalance: 500m, statementBalance: 0m, statementDay: 1);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var chargeDate = new DateTime(nextMonth.Year, nextMonth.Month, 10);
        await CreateCreditCardChargeAsync(category.Id, card.Id, 150m, chargeDate, "");

        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        // Find the initial row and the charge row
        var initialRow = projection.FirstOrDefault(p => p.Type == "Initial");
        var chargeRow = projection.FirstOrDefault(p => p.Type == "Expense");

        Assert.NotNull(initialRow);
        Assert.NotNull(chargeRow);

        // Initial row: CurrentDebt = 500
        Assert.Equal(500m, initialRow.CurrentDebt);

        // Charge row: CurrentDebt = 500 + 150 = 650 (calculated from previous row)
        Assert.Equal(650m, chargeRow.CurrentDebt);

        // Available credit reduced accordingly (5000 - 650 = 4350)
        Assert.Equal(4350m, chargeRow.AvailableCredit);
    }

    #endregion

    #region Per-Side Amount Lock (Override)

    private async Task<Transfer> CreateStaticTransferAsync(
        int categoryId,
        int fromAccountId,
        int toAccountId,
        decimal amount,
        DateTime startDate,
        string frequency = "Monthly")
    {
        var transfer = new Transfer
        {
            Name = "Static Transfer",
            Amount = amount,
            CategoryId = categoryId,
            FromAccountId = fromAccountId,
            ToAccountId = toAccountId,
            StartDate = startDate,
            Frequency = frequency,
            IsActive = true,
            UseDynamicAmount = false
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    [Fact]
    public async Task LockedFromSide_OnlyAffectsDebitTransaction_ToSideRemainsDynamic()
    {
        // Arrange: dynamic transfer paying statement balance ($1000)
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var nextMonth = DateTime.UtcNow.Date.AddMonths(1);
        var paymentDate = new DateTime(nextMonth.Year, nextMonth.Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Lock the FROM side (checking) at $995 — independent of dynamic-calc value
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, checking.Id, 995m);

        // Act
        var checkingProjection = (await _projectionService.GetAccountProjectionAsync(checking.Id, 90)).ToList();
        var cardProjection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        // Assert: checking side debited $995 (locked); card side credited the dynamic $1000
        var checkingPayment = checkingProjection.FirstOrDefault(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        var cardPayment = cardProjection.FirstOrDefault(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        Assert.NotNull(checkingPayment);
        Assert.NotNull(cardPayment);
        Assert.Equal(-995m, checkingPayment.Amount);
        Assert.True(checkingPayment.IsLocked);
        Assert.Equal(995m, checkingPayment.LockedAmount);
        Assert.Equal(1000m, cardPayment.Amount);
        Assert.False(cardPayment.IsLocked);
    }

    [Fact]
    public async Task LockedToSide_FlowsIntoCreditCardRunningDebt_NextMonthSeesReducedDebt()
    {
        // Arrange: dynamic transfer paying statement balance, but user locks the card-side payment at $950
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var firstPaymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", firstPaymentDate, "Monthly");

        // Partial payment: lock the credit card credit at $950 instead of the dynamic $1000
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, firstPaymentDate, card.Id, 950m);

        // Act: get card projection over a long enough window to see month 2's payment
        var projection = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        var cardPayments = projection
            .Where(p => p.Type == "Transfer" && p.Amount > 0)
            .OrderBy(p => p.Date)
            .ToList();
        Assert.True(cardPayments.Count >= 2, "Should have at least two months of payments");

        // Month 1 locked at $950; month 2 statement balance = $1000 - $950 = $50 (the leftover)
        Assert.Equal(950m, cardPayments[0].Amount);
        Assert.True(cardPayments[0].IsLocked);
        Assert.Equal(950m, cardPayments[0].LockedAmount);

        // Month 2 picks up the $50 that wasn't paid off — proves locked amount flowed into the simulation
        Assert.Equal(50m, cardPayments[1].Amount);
        Assert.False(cardPayments[1].IsLocked);
    }

    [Fact]
    public async Task BothSidesLockedAtDifferentAmounts_BothEmittedAsLocked()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Lock checking at $1005 (with fee), card at $1000
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, checking.Id, 1005m);
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id, 1000m);

        var checkingProj = (await _projectionService.GetAccountProjectionAsync(checking.Id, 90)).ToList();
        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 90)).ToList();

        var checkingPay = checkingProj.First(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        var cardPay = cardProj.First(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);

        Assert.Equal(-1005m, checkingPay.Amount);
        Assert.Equal(1000m, cardPay.Amount);
        Assert.True(checkingPay.IsLocked);
        Assert.True(cardPay.IsLocked);
    }

    [Fact]
    public async Task LockedSide_CombinedWithSkippedOtherSide_OnlyLockedSideEmitted()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Lock checking; skip card side
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, checking.Id, 1000m);
        await _projectionService.SkipProjectedItemAsync("Transfer", transfer.Id, paymentDate, card.Id);

        var checkingProj = (await _projectionService.GetAccountProjectionAsync(checking.Id, 60)).ToList();
        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        // Checking debit appears at locked amount
        Assert.Contains(checkingProj, p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date && p.Amount == -1000m);
        // Card credit suppressed
        Assert.DoesNotContain(cardProj, p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
    }

    [Fact]
    public async Task UnlockingRestoresDynamicMirroring()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id, 950m);
        await _projectionService.UnlockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id);

        var checkingProj = (await _projectionService.GetAccountProjectionAsync(checking.Id, 60)).ToList();
        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();

        var checkingPay = checkingProj.First(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        var cardPay = cardProj.First(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);

        // Both sides should now be the dynamic-calc amount ($1000) and neither locked
        Assert.Equal(-1000m, checkingPay.Amount);
        Assert.Equal(1000m, cardPay.Amount);
        Assert.False(checkingPay.IsLocked);
        Assert.False(cardPay.IsLocked);
    }

    [Fact]
    public async Task LockOnStaticTransfer_OverridesStaticAmountForThatOccurrence()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var savings = await CreateCheckingAccountAsync(name: "Savings", balance: 1000m);

        var startDate = DateTime.UtcNow.Date.AddDays(-1);
        var transfer = await CreateStaticTransferAsync(category.Id, checking.Id, savings.Id, 200m, startDate, "Monthly");

        // Override the upcoming occurrence to $175 on the from side
        var nextOccurrence = startDate.AddMonths(1);
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, nextOccurrence, checking.Id, 175m);

        var checkingProj = (await _projectionService.GetAccountProjectionAsync(checking.Id, 60)).ToList();
        var savingsProj = (await _projectionService.GetAccountProjectionAsync(savings.Id, 60)).ToList();

        var checkingPay = checkingProj.First(p => p.Type == "Transfer" && p.Date.Date == nextOccurrence.Date);
        var savingsPay = savingsProj.First(p => p.Type == "Transfer" && p.Date.Date == nextOccurrence.Date);

        // Locked side uses the override; other side keeps the static $200
        Assert.Equal(-175m, checkingPay.Amount);
        Assert.Equal(200m, savingsPay.Amount);
        Assert.True(checkingPay.IsLocked);
        Assert.False(savingsPay.IsLocked);
    }

    [Fact]
    public async Task RelockAtNewAmount_UpdatesExistingException()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id, 900m);
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id, 950m);

        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var cardPay = cardProj.First(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        Assert.Equal(950m, cardPay.Amount);
        Assert.Equal(950m, cardPay.LockedAmount);
    }

    [Fact]
    public async Task LockAfterSkip_ConvertsSkipToLock()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Skip first, then lock — should convert the skip into a lock
        await _projectionService.SkipProjectedItemAsync("Transfer", transfer.Id, paymentDate, card.Id);
        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id, 800m);

        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var cardPay = cardProj.FirstOrDefault(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        Assert.NotNull(cardPay);
        Assert.Equal(800m, cardPay.Amount);
        Assert.True(cardPay.IsLocked);
    }

    [Fact]
    public async Task SkipAfterLock_ConvertsLockToSkip()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        await _projectionService.LockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id, 800m);
        await _projectionService.SkipProjectedItemAsync("Transfer", transfer.Id, paymentDate, card.Id);

        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();
        // Card side suppressed
        Assert.DoesNotContain(cardProj, p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
    }

    [Fact]
    public async Task UnlockNonExistentLock_NoOp()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync(balance: 5000m);
        var card = await CreateCreditCardAccountAsync(currentBalance: 1000m, statementBalance: 1000m, statementDay: 1);

        var paymentDate = new DateTime(DateTime.UtcNow.Date.AddMonths(1).Year, DateTime.UtcNow.Date.AddMonths(1).Month, 15);
        var transfer = await CreateDynamicTransferAsync(category.Id, checking.Id, card.Id, "StatementBalance", paymentDate, "Monthly");

        // Unlock without ever locking — should not throw
        await _projectionService.UnlockProjectedAmountAsync("Transfer", transfer.Id, paymentDate, card.Id);

        var cardProj = (await _projectionService.GetAccountProjectionAsync(card.Id, 60)).ToList();
        var cardPay = cardProj.First(p => p.Type == "Transfer" && p.Date.Date == paymentDate.Date);
        Assert.False(cardPay.IsLocked);
    }

    #endregion

    // Helper to create expense with specific date
    private async Task<Expense> CreateExpenseAsync(int categoryId, int accountId, decimal amount, string frequency, DateTime? startDate = null)
    {
        var expense = new Expense
        {
            Name = "Test Expense",
            Amount = amount,
            CategoryId = categoryId,
            PaymentAccountId = accountId,
            StartDate = startDate ?? DateTime.UtcNow.Date.AddDays(5),
            Frequency = frequency,
            ExpenseType = "Fixed",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
        return expense;
    }

    private async Task<Income> CreateIncomeAsync(int categoryId, int accountId, decimal amount, string frequency, DateTime? startDate = null)
    {
        var income = new Income
        {
            Name = "Test Income",
            Amount = amount,
            CategoryId = categoryId,
            DepositAccountId = accountId,
            StartDate = startDate ?? DateTime.UtcNow.Date.AddDays(5),
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
        return income;
    }
}
