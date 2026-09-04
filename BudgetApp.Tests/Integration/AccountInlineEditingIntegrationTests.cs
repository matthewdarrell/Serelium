using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Integration;

/// <summary>
/// Integration tests for inline balance editing functionality
/// Tests simulate real user workflows of clicking and editing balances inline
/// </summary>
public class AccountInlineEditingIntegrationTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly AccountService _accountService;
    private readonly ExpenseService _expenseService;
    private readonly ProjectionService _projectionService;
    private readonly CategoryService _categoryService;

    public AccountInlineEditingIntegrationTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _accountService = new AccountService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
        _categoryService = new CategoryService(_unitOfWork, new PlanContextService());
        _expenseService = new ExpenseService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
        _projectionService = new ProjectionService(_unitOfWork, new PlanContextService());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    private async Task<Category> CreateDefaultCategoryAsync()
    {
        var category = new Category
        {
            Name = "Fixed",
            Description = "Fixed expenses",
            Type = CategoryType.Fixed,
            Color = "#000000"
        };
        return await _categoryService.CreateCategoryAsync(category);
    }

    [Fact]
    public async Task UserEditsCheckingAccountBalance_ProjectionsShouldRecalculate()
    {
        // Arrange - User has a checking account with a recurring expense
        var category = await CreateDefaultCategoryAsync();
        var account = new CheckingAccount
        {
            Name = "Test Checking",
            Balance = 2000m,
            Description = "Testing inline edit"
        };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        var expense = new Expense
        {
            Name = "Rent",
            Amount = 1500m,
            StartDate = DateTime.UtcNow,
            Frequency = "Monthly",
            PaymentAccountId = createdAccount.Id,
            CategoryId = category.Id,
            IsActive = true
        };
        await _expenseService.CreateExpenseAsync(expense);

        // Get initial projection
        var initialProjection = await _projectionService.GetProjectedBalanceAsync(createdAccount.Id, DateTime.UtcNow.AddDays(30));

        // Act - User clicks balance, edits it inline from $2000 to $5000, and saves
        var accountToUpdate = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.NotNull(accountToUpdate);
        accountToUpdate.Balance = 5000m;
        await _accountService.UpdateAccountAsync(accountToUpdate);

        // Get updated projection
        var updatedProjection = await _projectionService.GetProjectedBalanceAsync(createdAccount.Id, DateTime.UtcNow.AddDays(30));

        // Assert - Projection should reflect the new starting balance
        Assert.NotEqual(initialProjection, updatedProjection);
        Assert.True(updatedProjection > initialProjection,
            "New projection should be higher due to increased starting balance");

        // Verify the account balance was actually updated
        var finalAccount = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.Equal(5000m, finalAccount!.Balance);
    }

    [Fact]
    public async Task UserEditsCreditCardBalances_BothFieldsShouldPersist()
    {
        // Arrange - User has a credit card and wants to update both balances inline
        var creditCard = new CreditCardAccount
        {
            Name = "Test Card",
            Balance = 4000m,
            CreditLimit = 5000m,
            CurrentBalance = 1000m,
            StatementBalance = 800m,
            PaymentDate = 15,
            StatementDay = 1,
            AutoPay = false
        };
        var createdCard = await _accountService.CreateAccountAsync(creditCard);

        // Act - User clicks credit card row, edits both Current and Statement balances inline
        var cardToUpdate = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(cardToUpdate);

        // Simulate inline edit: user changes both balances
        cardToUpdate.CurrentBalance = 1500m;
        cardToUpdate.StatementBalance = 1400m;
        cardToUpdate.Balance = cardToUpdate.AvailableCredit ?? 0; // Recalculate available credit

        await _accountService.UpdateAccountAsync(cardToUpdate);

        // Assert - Both balances should be persisted
        var updatedCard = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(updatedCard);
        Assert.Equal(1500m, updatedCard.CurrentBalance);
        Assert.Equal(1400m, updatedCard.StatementBalance);
        Assert.NotNull(updatedCard.UpdatedDate);
    }

    [Fact]
    public async Task StatementBalanceMismatch_ShouldShowWarningButNotBlock()
    {
        // Arrange - User creates a credit card
        var creditCard = new CreditCardAccount
        {
            Name = "Test Card",
            Balance = 4500m,
            CreditLimit = 5000m,
            CurrentBalance = 500m,
            StatementBalance = 300m,
            PaymentDate = 15,
            StatementDay = 1
        };
        var createdCard = await _accountService.CreateAccountAsync(creditCard);

        // Act - User edits statement balance to be higher than current balance (unusual but valid scenario)
        var cardToUpdate = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(cardToUpdate);

        cardToUpdate.StatementBalance = 1000m; // Higher than current balance (500)

        // Should NOT throw exception - this is valid, just shows warning badge
        var updatedCard = await _accountService.UpdateAccountAsync(cardToUpdate);

        // Assert - Save should succeed despite mismatch
        var finalCard = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(finalCard);
        Assert.Equal(1000m, finalCard.StatementBalance);
        Assert.Equal(500m, finalCard.CurrentBalance);

        // Verify mismatch would trigger warning badge (logic from UI)
        var hasMismatch = finalCard.StatementBalance > finalCard.CurrentBalance;
        Assert.True(hasMismatch, "Statement balance mismatch should be detected");
    }

    [Fact]
    public async Task UserEditsMultipleAccountsSequentially_AllShouldPersist()
    {
        // Arrange - User has multiple accounts and wants to update them all inline
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount
        {
            Name = "Checking",
            Balance = 1000m
        });

        var savings = await _accountService.CreateAccountAsync(new SavingsAccount
        {
            Name = "Savings",
            Balance = 5000m
        });

        var creditCard = await _accountService.CreateAccountAsync(new CreditCardAccount
        {
            Name = "Credit Card",
            Balance = 4500m,
            CreditLimit = 5000m,
            CurrentBalance = 500m,
            StatementBalance = 400m,
            PaymentDate = 15,
            StatementDay = 1
        });

        // Act - User edits all three accounts inline, one after another
        var updatedChecking = await _accountService.GetAccountByIdAsync(checking.Id);
        Assert.NotNull(updatedChecking);
        updatedChecking.Balance = 2000m;
        await _accountService.UpdateAccountAsync(updatedChecking);

        var updatedSavings = await _accountService.GetAccountByIdAsync(savings.Id);
        Assert.NotNull(updatedSavings);
        updatedSavings.Balance = 7500m;
        await _accountService.UpdateAccountAsync(updatedSavings);

        var updatedCreditCard = await _accountService.GetAccountByIdAsync(creditCard.Id) as CreditCardAccount;
        Assert.NotNull(updatedCreditCard);
        updatedCreditCard.CurrentBalance = 800m;
        updatedCreditCard.StatementBalance = 750m;
        await _accountService.UpdateAccountAsync(updatedCreditCard);

        // Assert - All accounts should have updated values
        var finalChecking = await _accountService.GetAccountByIdAsync(checking.Id);
        var finalSavings = await _accountService.GetAccountByIdAsync(savings.Id);
        var finalCreditCard = await _accountService.GetAccountByIdAsync(creditCard.Id) as CreditCardAccount;

        Assert.Equal(2000m, finalChecking!.Balance);
        Assert.Equal(7500m, finalSavings!.Balance);
        Assert.NotNull(finalCreditCard);
        Assert.Equal(800m, finalCreditCard.CurrentBalance);
        Assert.Equal(750m, finalCreditCard.StatementBalance);
    }

    [Fact]
    public async Task UserEditsBalanceWithNegativeValue_ShouldAcceptOverdraft()
    {
        // Arrange - User has a checking account
        var account = new CheckingAccount
        {
            Name = "Test Checking",
            Balance = 500m
        };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Act - User edits balance to negative (overdraft situation)
        var accountToUpdate = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.NotNull(accountToUpdate);
        accountToUpdate.Balance = -250m; // Overdraft
        var updatedAccount = await _accountService.UpdateAccountAsync(accountToUpdate);

        // Assert - Negative balance should be accepted (valid overdraft scenario)
        Assert.Equal(-250m, updatedAccount.Balance);

        var finalAccount = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.Equal(-250m, finalAccount!.Balance);
    }

    [Fact]
    public async Task UserEditsBalanceToZero_ShouldSucceed()
    {
        // Arrange - User has an account they want to zero out
        var account = new CheckingAccount
        {
            Name = "Test Checking",
            Balance = 1000m
        };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Act - User edits balance to exactly zero
        var accountToUpdate = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.NotNull(accountToUpdate);
        accountToUpdate.Balance = 0m;
        var updatedAccount = await _accountService.UpdateAccountAsync(accountToUpdate);

        // Assert - Zero balance should be accepted
        Assert.Equal(0m, updatedAccount.Balance);
    }

    [Fact]
    public async Task UserEditsCreditCardStatementBalance_WithoutChangingCurrentBalance_ShouldOnlyUpdateStatement()
    {
        // Arrange - User has a credit card and only wants to update statement balance
        var creditCard = new CreditCardAccount
        {
            Name = "Test Card",
            Balance = 4000m,
            CreditLimit = 5000m,
            CurrentBalance = 1000m,
            StatementBalance = 800m,
            PaymentDate = 15,
            StatementDay = 1
        };
        var createdCard = await _accountService.CreateAccountAsync(creditCard);

        // Act - User only edits statement balance (simulating clicking just that field)
        var cardToUpdate = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(cardToUpdate);

        var originalCurrentBalance = cardToUpdate.CurrentBalance;
        cardToUpdate.StatementBalance = 950m; // Only change statement balance

        await _accountService.UpdateAccountAsync(cardToUpdate);

        // Assert - Only statement balance should change, current balance unchanged
        var updatedCard = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(updatedCard);
        Assert.Equal(950m, updatedCard.StatementBalance);
        Assert.Equal(originalCurrentBalance, updatedCard.CurrentBalance); // Unchanged
    }
}
