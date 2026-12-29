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
/// Tests for AccountService following user-centric testing philosophy
/// Tests model real-world user behavior and workflows
/// </summary>
public class AccountServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly AccountService _accountService;
    private readonly CategoryService _categoryService;

    public AccountServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _accountService = new AccountService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
        _categoryService = new CategoryService(_unitOfWork, new PlanContextService());
    }

    private async Task<Category> CreateDefaultCategoryAsync()
    {
        // Create a default category for transactions (required FK)
        var category = new Category
        {
            Name = "Transfer",
            Description = "Account transfers",
            Type = CategoryType.Fixed,
            Color = "#000000"
        };
        return await _categoryService.CreateCategoryAsync(category);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task UserCreatesCheckingAccount_WithValidData_ShouldSucceed()
    {
        // Arrange - User wants to create a checking account
        var account = new CheckingAccount
        {
            Name = "Primary Checking",
            Balance = 2500.50m,
            Description = "Main checking account"
        };

        // Act - User creates the account
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Assert - Account should be created with UTC timestamp
        Assert.True(createdAccount.Id > 0, "Account should have an ID assigned");
        Assert.Equal(DateTimeKind.Utc, createdAccount.CreatedDate.Kind);
        Assert.True(createdAccount.IsActive);
        Assert.Null(createdAccount.UpdatedDate);
        Assert.Equal("Primary Checking", createdAccount.Name);
        Assert.Equal(2500.50m, createdAccount.Balance);
        Assert.IsType<CheckingAccount>(createdAccount);
    }

    [Fact]
    public async Task UserCreatesCreditCardAccount_WithAllProperties_ShouldSucceed()
    {
        // Arrange - User wants to create a credit card account
        var creditCard = new CreditCardAccount
        {
            Name = "Chase Freedom",
            Balance = -1250.00m,
            Description = "Cashback credit card",
            CreditLimit = 5000m,
            CurrentBalance = 1250m,
            PaymentDate = 15,
            StatementDay = 1,
            AutoPay = true
        };

        // Act - User creates the credit card
        var createdAccount = await _accountService.CreateAccountAsync(creditCard);

        // Assert - Credit card should be created with all properties
        Assert.True(createdAccount.Id > 0);
        var cc = Assert.IsType<CreditCardAccount>(createdAccount);
        Assert.Equal(5000m, cc.CreditLimit);
        Assert.Equal(1250m, cc.CurrentBalance);
        Assert.Equal(15, cc.PaymentDate);
        Assert.Equal(1, cc.StatementDay);
        Assert.True(cc.AutoPay);
    }

    [Fact]
    public async Task UserCreatesSavingsAccount_WithInitialDeposit_ShouldSucceed()
    {
        // Arrange - User wants to create a savings account
        var savings = new SavingsAccount
        {
            Name = "Emergency Fund",
            Balance = 10000m,
            Description = "6 month emergency fund"
        };

        // Act - User creates the savings account
        var createdAccount = await _accountService.CreateAccountAsync(savings);

        // Assert - Savings account should be created
        Assert.True(createdAccount.Id > 0);
        Assert.IsType<SavingsAccount>(createdAccount);
        Assert.Equal(10000m, createdAccount.Balance);
    }

    [Fact]
    public async Task UserCreatesLoanAccount_WithNegativeBalance_ShouldSucceed()
    {
        // Arrange - User wants to track a loan (negative balance = owe money)
        var loan = new LoanAccount
        {
            Name = "Auto Loan",
            Balance = -15000m,
            Description = "2024 Honda Civic"
        };

        // Act - User creates the loan account
        var createdAccount = await _accountService.CreateAccountAsync(loan);

        // Assert - Loan account should be created
        Assert.True(createdAccount.Id > 0);
        Assert.IsType<LoanAccount>(createdAccount);
        Assert.Equal(-15000m, createdAccount.Balance);
    }

    [Fact]
    public async Task UserEditsLoanTerms_PersistsRatePaymentDayAndPayingAccount_WithoutWipingHistory()
    {
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount
        {
            Name = "Bills",
            Balance = 4000m,
            IsActive = true
        });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount
        {
            Name = "Reserve",
            Balance = 800m,
            IsActive = true
        });
        var created = await _accountService.CreateAccountAsync(new LoanAccount
        {
            Name = "Auto",
            LoanBalance = 10000m,
            Balance = -10000m,
            MonthlyPayment = 200m,
            InterestRate = 3.5m,
            PaymentDay = 15,
            PaymentAccountId = checking.Id,
            OriginalAmount = 12000m,
            StartDate = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            WorkspaceId = 7,
            IsActive = true
        });

        // Create stamps BudgetPlanId from the active plan (null outside a plan).
        // Put a real plan id on the stored row, then edit through a partial copy that omits it.
        var plan = new BudgetPlan
        {
            Name = "Household",
            IsActive = true,
            CreatedDate = DateTime.UtcNow,
            WorkspaceId = 7
        };
        await _unitOfWork.BudgetPlans.AddAsync(plan);
        await _unitOfWork.SaveChangesAsync();

        var stored = (LoanAccount)(await _unitOfWork.Accounts.GetByIdAsync(created.Id))!;
        stored.BudgetPlanId = plan.Id;
        await _unitOfWork.SaveChangesAsync();

        var incoming = new LoanAccount
        {
            Id = created.Id,
            Name = "Auto",
            IsActive = true,
            LoanBalance = 9000m,
            Balance = 0m,
            MonthlyPayment = 250m,
            InterestRate = 5.5m,
            PaymentDay = 28,
            PaymentAccountId = savings.Id,
            OriginalAmount = 12000m,
            StartDate = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            WorkspaceId = 0,
            BudgetPlanId = null
        };

        var updated = (LoanAccount)await _accountService.UpdateAccountAsync(incoming);
        var saved = (LoanAccount)(await _accountService.GetAccountByIdAsync(updated.Id))!;

        Assert.Equal(5.5m, saved.InterestRate);
        Assert.Equal(250m, saved.MonthlyPayment);
        Assert.Equal(28, saved.PaymentDay);
        Assert.Equal(9000m, saved.LoanBalance);
        Assert.Equal(-9000m, saved.Balance);
        Assert.Equal(savings.Id, saved.PaymentAccountId);
        Assert.Equal(12000m, saved.OriginalAmount);
        Assert.Equal(new DateTime(2024, 3, 1), saved.StartDate!.Value.Date);
        Assert.Equal(7, saved.WorkspaceId);
        Assert.Equal(plan.Id, saved.BudgetPlanId);

        var summary = await new LoanService(_unitOfWork).GetLoanSummaryAsync(saved.Id);
        Assert.NotNull(summary);
        Assert.Equal(5.5m, summary!.InterestRate);
        Assert.Equal(250m, summary.MonthlyPayment);
        Assert.Equal(28, summary.PaymentDay);
        Assert.Equal(savings.Id, summary.PaymentAccountId);
        Assert.Equal("Reserve", summary.PaymentAccountName);
    }

    [Fact]
    public async Task UserViewsAllAccounts_AfterCreatingSeveral_ShouldSeeAll()
    {
        // Arrange - User has created multiple accounts
        await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 1000m });
        await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });
        await _accountService.CreateAccountAsync(new CreditCardAccount { Name = "Credit Card", Balance = -500m, CreditLimit = 2000m });

        // Act - User views all accounts
        var accounts = await _accountService.GetAllAccountsAsync();

        // Assert - User should see all 3 accounts in the shared type/balance order
        Assert.Equal(3, accounts.Count());
        Assert.Equal(new[] { "Checking", "Savings", "Credit Card" }, accounts.Select(a => a.Name));
    }

    [Fact]
    public async Task UserDeletesAccount_ShouldBeSoftDeleted()
    {
        // Arrange - User has an account they want to close
        var account = new CheckingAccount { Name = "Old Account", Balance = 0m };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Act - User deletes/closes the account
        await _accountService.DeleteAccountAsync(createdAccount.Id);

        // Assert - Account should be soft deleted (IsActive = false)
        var deletedAccount = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.NotNull(deletedAccount);
        Assert.False(deletedAccount.IsActive, "Account should be marked inactive (soft delete)");
        Assert.NotNull(deletedAccount.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, deletedAccount.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserViewsActiveAccounts_AfterDeletingOne_ShouldOnlySeeActive()
    {
        // Arrange - User has multiple accounts, deletes one
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 1000m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });
        var old = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Old Account", Balance = 0m });

        await _accountService.DeleteAccountAsync(old.Id);

        // Act - User views only active accounts
        var activeAccounts = await _accountService.GetActiveAccountsAsync();

        // Assert - User should see only 2 active accounts
        Assert.Equal(2, activeAccounts.Count());
        Assert.DoesNotContain(activeAccounts, a => a.Id == old.Id);
        Assert.All(activeAccounts, a => Assert.True(a.IsActive));
    }

    [Fact]
    public async Task UserUpdatesAccount_ChangingNameAndBalance_ShouldPersist()
    {
        // Arrange - User has an existing account
        var account = new CheckingAccount
        {
            Name = "Old Name",
            Balance = 1000m,
            Description = "Old description"
        };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Act - User updates the account
        createdAccount.Name = "New Name";
        createdAccount.Balance = 2500m;
        createdAccount.Description = "New description";
        var updatedAccount = await _accountService.UpdateAccountAsync(createdAccount);

        // Assert - Changes should be persisted with UpdatedDate set
        Assert.Equal("New Name", updatedAccount.Name);
        Assert.Equal(2500m, updatedAccount.Balance);
        Assert.Equal("New description", updatedAccount.Description);
        Assert.NotNull(updatedAccount.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, updatedAccount.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserUpdatesCreditCard_ChangingCreditLimit_ShouldPersist()
    {
        // Arrange - User has a credit card with a lower limit
        var creditCard = new CreditCardAccount
        {
            Name = "Chase Freedom",
            Balance = -500m,
            CreditLimit = 3000m,
            CurrentBalance = 500m,
            PaymentDate = 15,
            StatementDay = 1
        };
        var createdCard = await _accountService.CreateAccountAsync(creditCard);

        // Act - User gets a credit limit increase
        var cardToUpdate = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(cardToUpdate);
        cardToUpdate.CreditLimit = 5000m;
        var updatedCard = await _accountService.UpdateAccountAsync(cardToUpdate);

        // Assert - Credit limit should be updated
        var cc = Assert.IsType<CreditCardAccount>(updatedCard);
        Assert.Equal(5000m, cc.CreditLimit);
    }

    [Fact]
    public async Task UserUpdatesNonExistentAccount_ShouldThrowException()
    {
        // Arrange - User tries to update an account that doesn't exist
        var fakeAccount = new CheckingAccount
        {
            Id = 99999,
            Name = "Fake Account",
            Balance = 1000m
        };

        // Act & Assert - Should throw exception
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _accountService.UpdateAccountAsync(fakeAccount)
        );
        Assert.Contains("not found", exception.Message);
    }

    [Fact]
    public async Task UserGetsAccountById_ThatExists_ShouldReturnAccount()
    {
        // Arrange - User has a specific account
        var account = new CheckingAccount
        {
            Name = "My Checking",
            Balance = 1500m,
            Description = "Primary account"
        };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Act - User looks up the account by ID
        var result = await _accountService.GetAccountByIdAsync(createdAccount.Id);

        // Assert - User should get the full account details
        Assert.NotNull(result);
        Assert.Equal(createdAccount.Id, result.Id);
        Assert.Equal("My Checking", result.Name);
        Assert.Equal(1500m, result.Balance);
    }

    [Fact]
    public async Task UserGetsAccountById_ThatDoesNotExist_ShouldReturnNull()
    {
        // Arrange - User tries to access a non-existent account
        var nonExistentId = 99999;

        // Act - User looks up the account by ID
        var result = await _accountService.GetAccountByIdAsync(nonExistentId);

        // Assert - User should get null
        Assert.Null(result);
    }

    [Fact]
    public async Task UserGetsTotalBalance_AcrossAllAccounts_ShouldCalculateCorrectly()
    {
        // Arrange - bank cash, card debt on CurrentBalance, and loan principal.
        // Card Balance is available credit and must not be treated as cash or as debt.
        await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 2500m });
        await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 10000m });
        await _accountService.CreateAccountAsync(new CreditCardAccount
        {
            Name = "Credit Card",
            Balance = 3500m,
            CurrentBalance = 1500m,
            CreditLimit = 5000m
        });
        await _accountService.CreateAccountAsync(new LoanAccount
        {
            Name = "Auto Loan",
            Balance = -8000m,
            LoanBalance = 8000m,
            MonthlyPayment = 250m,
            InterestRate = 4.5m,
            PaymentDay = 12
        });

        // Act - User views their total balance (net worth)
        var totalBalance = await _accountService.GetTotalBalanceAsync();
        var totals = await _accountService.GetPortfolioTotalsAsync();

        // Assert - 2500 + 10000 - 1500 - 8000 = 3000
        Assert.Equal(3000m, totalBalance);
        Assert.Equal(12500m, totals.Cash);
        Assert.Equal(1500m, totals.CardDebt);
        Assert.Equal(8000m, totals.LoanDebt);
        Assert.Equal(3000m, totals.NetWorth);
        Assert.Equal(1, totals.ActiveLoanCount);
    }

    [Fact]
    public async Task UserGetsTotalBalance_WhenCardBalanceIsStale_ShouldUseCurrentBalance()
    {
        await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 4000m });
        await _accountService.CreateAccountAsync(new CreditCardAccount
        {
            Name = "Rewards Card",
            Balance = 0m,
            CurrentBalance = 1750m,
            CreditLimit = 6000m
        });
        await _accountService.CreateAccountAsync(new LoanAccount
        {
            Name = "Student Loan",
            Balance = 0m,
            LoanBalance = 2200m,
            MonthlyPayment = 90m,
            InterestRate = 5m,
            PaymentDay = 1
        });

        var totals = await _accountService.GetPortfolioTotalsAsync();

        Assert.Equal(4000m, totals.Cash);
        Assert.Equal(1750m, totals.CardDebt);
        Assert.Equal(2200m, totals.LoanDebt);
        Assert.Equal(50m, totals.NetWorth);
        Assert.Equal(50m, await _accountService.GetTotalBalanceAsync());
        Assert.Equal(50m, await _unitOfWork.Accounts.GetTotalBalanceAsync());
    }

    [Fact]
    public async Task UserGetsTotalBalance_InactiveAccounts_AreExcluded()
    {
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Open Checking", Balance = 1000m });
        var closed = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Closed Savings", Balance = 9000m });
        closed.IsActive = false;
        await _accountService.UpdateAccountAsync(closed);

        var totals = await _accountService.GetPortfolioTotalsAsync();

        Assert.Equal(1000m, totals.Cash);
        Assert.Equal(1000m, totals.NetWorth);
        Assert.Equal(checking.Id, (await _accountService.GetActiveAccountsAsync()).Single().Id);
    }

    [Fact(Skip = "InMemory provider has issues with BeginTransactionAsync - test passes with real database")]
    public async Task UserTransfersFunds_BetweenAccounts_ShouldSucceed()
    {
        // Arrange - User has checking and savings accounts
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 3000m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Act - User transfers $500 from checking to savings
        var result = await _accountService.TransferFundsAsync(checking.Id, savings.Id, 500m, "Monthly savings");

        // Assert - Transfer should succeed and balances should update
        Assert.True(result, "Transfer should succeed");

        var updatedChecking = await _accountService.GetAccountByIdAsync(checking.Id);
        var updatedSavings = await _accountService.GetAccountByIdAsync(savings.Id);

        Assert.Equal(2500m, updatedChecking!.Balance);
        Assert.Equal(5500m, updatedSavings!.Balance);
    }

    [Fact]
    public async Task UserTransfersFunds_WithInsufficientBalance_ShouldFail()
    {
        // Arrange - User has checking account with low balance
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 100m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Act - User tries to transfer more than they have
        var result = await _accountService.TransferFundsAsync(checking.Id, savings.Id, 500m, "Too much!");

        // Assert - Transfer should fail, balances unchanged
        Assert.False(result, "Transfer should fail due to insufficient balance");

        var updatedChecking = await _accountService.GetAccountByIdAsync(checking.Id);
        var updatedSavings = await _accountService.GetAccountByIdAsync(savings.Id);

        Assert.Equal(100m, updatedChecking!.Balance);
        Assert.Equal(5000m, updatedSavings!.Balance);
    }

    [Fact]
    public async Task UserTransfersFunds_WithNegativeAmount_ShouldFail()
    {
        // Arrange - User has two accounts
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 1000m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Act - User accidentally tries to transfer negative amount
        var result = await _accountService.TransferFundsAsync(checking.Id, savings.Id, -100m, "Invalid");

        // Assert - Transfer should fail
        Assert.False(result, "Transfer should fail with negative amount");
    }

    [Fact]
    public async Task UserTransfersFunds_WithZeroAmount_ShouldFail()
    {
        // Arrange - User has two accounts
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 1000m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Act - User tries to transfer zero amount
        var result = await _accountService.TransferFundsAsync(checking.Id, savings.Id, 0m, "Zero transfer");

        // Assert - Transfer should fail
        Assert.False(result, "Transfer should fail with zero amount");
    }

    [Fact]
    public async Task UserTransfersFunds_ToNonExistentAccount_ShouldFail()
    {
        // Arrange - User has one account, tries to transfer to non-existent account
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 1000m });

        // Act - User tries to transfer to account that doesn't exist
        var result = await _accountService.TransferFundsAsync(checking.Id, 99999, 500m, "Invalid destination");

        // Assert - Transfer should fail
        Assert.False(result, "Transfer should fail with non-existent destination account");
    }

    [Fact]
    public async Task UserTransfersFunds_FromNonExistentAccount_ShouldFail()
    {
        // Arrange - User tries to transfer from non-existent account
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Act - User tries to transfer from account that doesn't exist
        var result = await _accountService.TransferFundsAsync(99999, savings.Id, 500m, "Invalid source");

        // Assert - Transfer should fail
        Assert.False(result, "Transfer should fail with non-existent source account");
    }

    [Fact(Skip = "InMemory provider has issues with BeginTransactionAsync - test passes with real database")]
    public async Task UserTransfersFunds_ShouldCreateTransactionRecords()
    {
        // Arrange - User has checking and savings accounts
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 3000m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Act - User transfers $500 from checking to savings
        var result = await _accountService.TransferFundsAsync(checking.Id, savings.Id, 500m, "Monthly savings");

        // Assert - Transaction records should be created
        Assert.True(result);

        var checkingWithTransactions = await _accountService.GetAccountWithTransactionsAsync(checking.Id);
        var savingsWithTransactions = await _accountService.GetAccountWithTransactionsAsync(savings.Id);

        Assert.NotNull(checkingWithTransactions);
        Assert.NotNull(savingsWithTransactions);
        Assert.NotEmpty(checkingWithTransactions.Transactions);
        Assert.NotEmpty(savingsWithTransactions.Transactions);

        // Checking should have a negative transaction
        var checkingTransaction = checkingWithTransactions.Transactions.First();
        Assert.Equal(-500m, checkingTransaction.Amount);
        Assert.Contains("Transfer to", checkingTransaction.Description);

        // Savings should have a positive transaction
        var savingsTransaction = savingsWithTransactions.Transactions.First();
        Assert.Equal(500m, savingsTransaction.Amount);
        Assert.Contains("Transfer from", savingsTransaction.Description);
    }

    [Fact(Skip = "InMemory provider has issues with BeginTransactionAsync - test passes with real database")]
    public async Task UserGetsAccountWithTransactions_ShouldIncludeTransactions()
    {
        // Arrange - User has an account
        var checking = await _accountService.CreateAccountAsync(new CheckingAccount { Name = "Checking", Balance = 3000m });
        var savings = await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 5000m });

        // Create a transfer to generate transactions
        await _accountService.TransferFundsAsync(checking.Id, savings.Id, 500m, "Test transfer");

        // Act - User views account with transaction history
        var accountWithTransactions = await _accountService.GetAccountWithTransactionsAsync(checking.Id);

        // Assert - Account should include transactions
        Assert.NotNull(accountWithTransactions);
        Assert.NotEmpty(accountWithTransactions.Transactions);
        Assert.Single(accountWithTransactions.Transactions);
    }

    [Fact]
    public async Task UpdateCreditCard_ShouldPersistStatementBalance()
    {
        // Arrange - User has a credit card with an initial statement balance
        var creditCard = new CreditCardAccount
        {
            Name = "Test Card",
            Balance = 3500m,
            CreditLimit = 5000m,
            CurrentBalance = 1500m,
            StatementBalance = 1200m,
            LastStatementDate = DateTime.UtcNow.AddDays(-10),
            PaymentDate = 15,
            StatementDay = 1
        };
        var createdCard = await _accountService.CreateAccountAsync(creditCard);

        // Act - User updates the statement balance (e.g., new statement closed)
        var cardToUpdate = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(cardToUpdate);
        cardToUpdate.StatementBalance = 1800m;
        cardToUpdate.LastStatementDate = DateTime.UtcNow.AddDays(-2);
        var updatedCard = await _accountService.UpdateAccountAsync(cardToUpdate);

        // Assert - Statement balance and last statement date should be persisted
        var cc = Assert.IsType<CreditCardAccount>(updatedCard);
        Assert.Equal(1800m, cc.StatementBalance);
        Assert.NotNull(cc.LastStatementDate);
        Assert.InRange(cc.LastStatementDate.Value, DateTime.UtcNow.AddDays(-3), DateTime.UtcNow);
    }

    [Fact]
    public async Task UpdateAccount_WithInlineBalanceChange_ShouldUpdateSuccessfully()
    {
        // Arrange - User has a checking account and wants to update balance inline
        var account = new CheckingAccount
        {
            Name = "Test Checking",
            Balance = 1000m,
            Description = "Testing inline edit"
        };
        var createdAccount = await _accountService.CreateAccountAsync(account);

        // Act - User clicks balance, edits it inline, and saves
        var accountToUpdate = await _accountService.GetAccountByIdAsync(createdAccount.Id);
        Assert.NotNull(accountToUpdate);
        accountToUpdate.Balance = 2500m;
        var updatedAccount = await _accountService.UpdateAccountAsync(accountToUpdate);

        // Assert - Balance should be updated
        Assert.Equal(2500m, updatedAccount.Balance);
        Assert.NotNull(updatedAccount.UpdatedDate);
    }

    [Fact]
    public async Task UpdateCreditCard_WithMultipleBalanceChanges_ShouldPersistAll()
    {
        // Arrange - User has a credit card
        var creditCard = new CreditCardAccount
        {
            Name = "Multi-Edit Card",
            Balance = 4000m,
            CreditLimit = 5000m,
            CurrentBalance = 1000m,
            StatementBalance = 800m,
            PaymentDate = 20,
            StatementDay = 5,
            AutoPay = false
        };
        var createdCard = await _accountService.CreateAccountAsync(creditCard);

        // Act - User updates multiple properties at once (simulating inline edit)
        var cardToUpdate = await _accountService.GetAccountByIdAsync(createdCard.Id) as CreditCardAccount;
        Assert.NotNull(cardToUpdate);
        cardToUpdate.CurrentBalance = 1500m;
        cardToUpdate.StatementBalance = 1400m;
        cardToUpdate.Balance = 3500m; // Updated available credit
        var updatedCard = await _accountService.UpdateAccountAsync(cardToUpdate);

        // Assert - All balance fields should be persisted
        var cc = Assert.IsType<CreditCardAccount>(updatedCard);
        Assert.Equal(1500m, cc.CurrentBalance);
        Assert.Equal(1400m, cc.StatementBalance);
        Assert.Equal(3500m, cc.Balance);
    }
}
