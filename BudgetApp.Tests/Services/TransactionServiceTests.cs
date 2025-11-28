using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for TransactionService following user-centric testing philosophy
/// Tests model real-world user behavior and workflows
/// </summary>
public class TransactionServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly Mock<ILoanService> _mockLoanService;
    private readonly TransactionService _transactionService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public TransactionServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _mockLoanService = new Mock<ILoanService>();
        _transactionService = new TransactionService(_unitOfWork, _mockLoanService.Object);
        _categoryService = new CategoryService(_unitOfWork);
        _accountService = new AccountService(_unitOfWork);

        // Setup mock for loan service to return empty list by default
        _mockLoanService.Setup(x => x.GetActiveLoansAsync())
            .ReturnsAsync(new List<LoanAccount>());
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<Category> CreateCategoryAsync(string name = "Test Category")
    {
        var category = new Category
        {
            Name = name,
            Description = "Test category",
            Type = CategoryType.Fixed,
            Color = "#000000"
        };
        return await _categoryService.CreateCategoryAsync(category);
    }

    private async Task<CheckingAccount> CreateCheckingAccountAsync(string name = "Test Checking", decimal balance = 1000m)
    {
        var account = new CheckingAccount
        {
            Name = name,
            Balance = balance,
            Description = "Test checking account"
        };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<CreditCardAccount> CreateCreditCardAccountAsync(string name = "Test Credit Card", decimal balance = -500m)
    {
        var account = new CreditCardAccount
        {
            Name = name,
            Balance = balance,
            CreditLimit = 5000m,
            CurrentBalance = Math.Abs(balance),
            PaymentDate = 15,
            StatementDay = 1
        };
        return (CreditCardAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<Expense> CreateExpenseAsync(Category category, Account? paymentAccount, string name = "Test Expense", decimal amount = 100m, string frequency = "Monthly")
    {
        var expense = new Expense
        {
            Name = name,
            Amount = amount,
            CategoryId = category.Id,
            PaymentAccountId = paymentAccount?.Id,
            StartDate = DateTime.Today,
            Frequency = frequency,
            ExpenseType = "Fixed",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();
        return expense;
    }

    private async Task<Income> CreateIncomeAsync(Category category, Account? depositAccount, string name = "Test Income", decimal amount = 2000m, string frequency = "Monthly")
    {
        var income = new Income
        {
            Name = name,
            Amount = amount,
            CategoryId = category.Id,
            DepositAccountId = depositAccount?.Id,
            StartDate = DateTime.Today,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
        return income;
    }

    private async Task<Transfer> CreateTransferAsync(Category category, Account? fromAccount, Account? toAccount, string name = "Test Transfer", decimal amount = 500m, string frequency = "Monthly")
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = amount,
            CategoryId = category.Id,
            FromAccountId = fromAccount?.Id,
            ToAccountId = toAccount?.Id,
            StartDate = DateTime.Today,
            Frequency = frequency,
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    #endregion

    #region CRUD Operations

    [Fact]
    public async Task UserCreatesTransaction_WithValidData_ShouldSucceed()
    {
        // Arrange - User has an account and category
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var transaction = new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Coffee Shop",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        };

        // Act - User creates a transaction
        var created = await _transactionService.CreateTransactionAsync(transaction);

        // Assert - Transaction should be created with UTC timestamp
        Assert.True(created.Id > 0);
        Assert.Equal(DateTimeKind.Utc, created.CreatedDate.Kind);
        Assert.Equal(-50m, created.Amount);
        Assert.Equal("Coffee Shop", created.Description);
    }

    [Fact]
    public async Task UserViewsAllTransactions_AfterCreatingSeveral_ShouldSeeAll()
    {
        // Arrange - User creates multiple transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        for (int i = 0; i < 3; i++)
        {
            await _transactionService.CreateTransactionAsync(new Transaction
            {
                AccountId = account.Id,
                CategoryId = category.Id,
                Amount = -25m * (i + 1),
                Description = $"Transaction {i + 1}",
                TransactionType = "Expense",
                TransactionDate = DateTime.Today
            });
        }

        // Act - User views all transactions
        var transactions = await _transactionService.GetAllTransactionsAsync();

        // Assert - User should see all 3 transactions
        Assert.Equal(3, transactions.Count());
    }

    [Fact]
    public async Task UserViewsTransactionsByAccount_ShouldOnlyShowAccountTransactions()
    {
        // Arrange - User has two accounts with different transactions
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking");
        var savings = await CreateCheckingAccountAsync("Savings");

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = checking.Id,
            CategoryId = category.Id,
            Amount = -100m,
            Description = "Checking Transaction",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = savings.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Savings Transaction",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        // Act - User views transactions for checking account only
        var checkingTransactions = await _transactionService.GetTransactionsByAccountAsync(checking.Id);

        // Assert - Should only see the checking transaction
        Assert.Single(checkingTransactions);
        Assert.Equal("Checking Transaction", checkingTransactions.First().Description);
    }

    [Fact]
    public async Task UserGetsTransactionById_ThatExists_ShouldReturnTransaction()
    {
        // Arrange - User has a transaction
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var created = await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -75m,
            Description = "Grocery Store",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        // Act - User looks up the transaction
        var result = await _transactionService.GetTransactionByIdAsync(created.Id);

        // Assert - Should return the transaction
        Assert.NotNull(result);
        Assert.Equal("Grocery Store", result.Description);
    }

    [Fact]
    public async Task UserGetsTransactionById_ThatDoesNotExist_ShouldReturnNull()
    {
        // Act - User looks up a non-existent transaction
        var result = await _transactionService.GetTransactionByIdAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    [Fact]
    public async Task UserUpdatesTransaction_ChangingAmount_ShouldPersist()
    {
        // Arrange - User has an existing transaction
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var created = await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Original Amount",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        // Act - User updates the amount
        created.Amount = -75m;
        created.Description = "Updated Amount";
        var updated = await _transactionService.UpdateTransactionAsync(created);

        // Assert - Changes should persist with UpdatedDate
        Assert.Equal(-75m, updated.Amount);
        Assert.Equal("Updated Amount", updated.Description);
        Assert.NotNull(updated.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, updated.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserDeletesTransaction_ShouldRemove()
    {
        // Arrange - User has a transaction
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var created = await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "To Be Deleted",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        // Act - User deletes the transaction
        await _transactionService.DeleteTransactionAsync(created.Id);

        // Assert - Transaction should be removed
        var result = await _transactionService.GetTransactionByIdAsync(created.Id);
        Assert.Null(result);
    }

    [Fact]
    public async Task UserDeletesMultipleTransactions_ByIds_ShouldRemoveAll()
    {
        // Arrange - User has multiple transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var ids = new List<int>();
        for (int i = 0; i < 3; i++)
        {
            var created = await _transactionService.CreateTransactionAsync(new Transaction
            {
                AccountId = account.Id,
                CategoryId = category.Id,
                Amount = -10m * (i + 1),
                Description = $"Transaction {i + 1}",
                TransactionType = "Expense",
                TransactionDate = DateTime.Today
            });
            ids.Add(created.Id);
        }

        // Act - User deletes multiple transactions
        await _transactionService.DeleteTransactionsByIdsAsync(ids);

        // Assert - All transactions should be removed
        var remaining = await _transactionService.GetAllTransactionsAsync();
        Assert.Empty(remaining);
    }

    [Fact]
    public async Task UserDeletesTransactionsByIds_WithEmptyList_ShouldDoNothing()
    {
        // Arrange - User has a transaction
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Should Remain",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        // Act - User calls delete with empty list
        await _transactionService.DeleteTransactionsByIdsAsync(new List<int>());

        // Assert - Transaction should still exist
        var remaining = await _transactionService.GetAllTransactionsAsync();
        Assert.Single(remaining);
    }

    [Fact]
    public async Task UserDeletesTransactionsByIds_WithNull_ShouldDoNothing()
    {
        // Arrange - User has a transaction
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Should Remain",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today
        });

        // Act - User calls delete with null list
        await _transactionService.DeleteTransactionsByIdsAsync(null!);

        // Assert - Transaction should still exist
        var remaining = await _transactionService.GetAllTransactionsAsync();
        Assert.Single(remaining);
    }

    #endregion

    #region Generate Projected Transactions - Expenses

    [Fact]
    public async Task UserGeneratesProjectedTransactions_FromExpenses_ShouldCreateNegativeTransactions()
    {
        // Arrange - User has a monthly expense linked to account
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        var expense = await CreateExpenseAsync(category, account, "Rent", 1500m, "Monthly");

        // Act - User generates projected transactions for next 90 days
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - Should create transactions for upcoming months
        Assert.True(created >= 1, "Should create at least 1 expense transaction");

        var transactions = await _transactionService.GetTransactionsByAccountAsync(account.Id);
        Assert.All(transactions, t =>
        {
            Assert.Equal(-1500m, t.Amount); // Expenses are negative
            Assert.Equal(expense.Id, t.ExpenseId);
            Assert.Equal("Expense", t.TransactionType);
        });
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_ExpenseWithoutAccount_ShouldSkip()
    {
        // Arrange - User has an expense without a payment account
        var category = await CreateCategoryAsync();
        await CreateExpenseAsync(category, null, "Unlinked Expense", 100m, "Monthly");

        // Act - User generates projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - No transactions created (expense has no payment account)
        Assert.Equal(0, created);
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_WithEndDate_ShouldRespectEndDate()
    {
        // Arrange - User has an expense that ends soon
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        var expense = new Expense
        {
            Name = "Short Term Expense",
            Amount = 100m,
            CategoryId = category.Id,
            PaymentAccountId = account.Id,
            StartDate = DateTime.Today,
            EndDate = DateTime.Today.AddDays(15), // Ends in 15 days
            Frequency = "Weekly",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();

        // Act - User generates projected transactions for 90 days
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - Should only create transactions within end date
        var transactions = await _transactionService.GetTransactionsByAccountAsync(account.Id);
        Assert.All(transactions, t => Assert.True(t.TransactionDate <= expense.EndDate.Value));
    }

    #endregion

    #region Generate Projected Transactions - Incomes

    [Fact]
    public async Task UserGeneratesProjectedTransactions_FromIncomes_ShouldCreatePositiveTransactions()
    {
        // Arrange - User has a monthly income linked to account
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        var income = await CreateIncomeAsync(category, account, "Salary", 5000m, "Monthly");

        // Act - User generates projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - Should create positive income transactions
        Assert.True(created >= 1, "Should create at least 1 income transaction");

        var transactions = await _transactionService.GetTransactionsByAccountAsync(account.Id);
        Assert.All(transactions, t =>
        {
            Assert.Equal(5000m, t.Amount); // Incomes are positive
            Assert.Equal(income.Id, t.IncomeId);
            Assert.Equal("Income", t.TransactionType);
        });
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_IncomeWithoutAccount_ShouldSkip()
    {
        // Arrange - User has an income without a deposit account
        var category = await CreateCategoryAsync();
        await CreateIncomeAsync(category, null, "Unlinked Income", 1000m, "Monthly");

        // Act - User generates projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - No transactions created
        Assert.Equal(0, created);
    }

    #endregion

    #region Generate Projected Transactions - Transfers

    [Fact]
    public async Task UserGeneratesProjectedTransactions_FromTransfers_ShouldCreatePairedTransactions()
    {
        // Arrange - User has a monthly transfer between accounts
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);
        var transfer = await CreateTransferAsync(category, checking, savings, "Monthly Savings", 500m, "Monthly");

        // Act - User generates projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - Should create paired transactions (2 per transfer occurrence)
        Assert.True(created >= 2, "Should create at least 2 transfer transactions (one pair)");

        var checkingTrans = await _transactionService.GetTransactionsByAccountAsync(checking.Id);
        var savingsTrans = await _transactionService.GetTransactionsByAccountAsync(savings.Id);

        // Checking should have negative (outgoing)
        Assert.All(checkingTrans, t =>
        {
            Assert.Equal(-500m, t.Amount);
            Assert.Equal(transfer.Id, t.TransferId);
        });

        // Savings should have positive (incoming)
        Assert.All(savingsTrans, t =>
        {
            Assert.Equal(500m, t.Amount);
            Assert.Equal(transfer.Id, t.TransferId);
        });
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_TransferWithMissingAccount_ShouldSkip()
    {
        // Arrange - User has a transfer with missing from account
        var category = await CreateCategoryAsync();
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);
        await CreateTransferAsync(category, null, savings, "Incomplete Transfer", 500m, "Monthly");

        // Act - User generates projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - No transactions created (transfer incomplete)
        Assert.Equal(0, created);
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_TransferPairsAreLinked()
    {
        // Arrange - User has a transfer
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);
        await CreateTransferAsync(category, checking, savings, "Monthly Savings", 500m, "Monthly");

        // Act - User generates projected transactions
        await _transactionService.GenerateProjectedTransactionsAsync(30);

        // Assert - Transfer pairs should be linked via TransferPairedId
        var checkingTrans = (await _transactionService.GetTransactionsByAccountAsync(checking.Id)).First();
        var savingsTrans = (await _transactionService.GetTransactionsByAccountAsync(savings.Id)).First();

        Assert.Equal(savingsTrans.Id, checkingTrans.TransferPairedId);
        Assert.Equal(checkingTrans.Id, savingsTrans.TransferPairedId);
    }

    #endregion

    #region Duplicate Prevention

    [Fact]
    public async Task UserGeneratesProjectedTransactions_CalledTwice_ShouldNotCreateDuplicates()
    {
        // Arrange - User has a monthly expense
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        await CreateExpenseAsync(category, account, "Rent", 1500m, "Monthly");

        // Act - User generates projected transactions twice
        var firstRun = await _transactionService.GenerateProjectedTransactionsAsync(90);
        var secondRun = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - Second run should not create duplicates
        Assert.True(firstRun > 0, "First run should create transactions");
        Assert.Equal(0, secondRun); // Second run should find existing and skip

        var transactions = await _transactionService.GetAllTransactionsAsync();
        Assert.Equal(firstRun, transactions.Count());
    }

    #endregion

    #region Projected Transaction Queries

    [Fact]
    public async Task UserViewsProjectedTransactionsForAccount_ShouldShowFutureOnly()
    {
        // Arrange - User has transactions (past and future)
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        // Past transaction
        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Past Transaction",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(-5)
        });

        // Future transaction
        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -100m,
            Description = "Future Transaction",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(5)
        });

        // Act - User views projected (future) transactions
        var projected = await _transactionService.GetProjectedTransactionsForAccountAsync(account.Id);

        // Assert - Should only show future transactions
        Assert.Single(projected);
        Assert.Equal("Future Transaction", projected.First().Description);
    }

    [Fact]
    public async Task UserViewsProjectedTransactionsForAccount_ShouldBeOrderedByDate()
    {
        // Arrange - User has future transactions in random order
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Third",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(15)
        });

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -25m,
            Description = "First",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(5)
        });

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -75m,
            Description = "Second",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(10)
        });

        // Act - User views projected transactions
        var projected = (await _transactionService.GetProjectedTransactionsForAccountAsync(account.Id)).ToList();

        // Assert - Should be ordered chronologically
        Assert.Equal(3, projected.Count);
        Assert.Equal("First", projected[0].Description);
        Assert.Equal("Second", projected[1].Description);
        Assert.Equal("Third", projected[2].Description);
    }

    #endregion

    #region Clear Projected Transactions

    [Fact]
    public async Task UserClearsProjectedTransactions_ShouldRemoveFutureOnly()
    {
        // Arrange - User has past and future transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        // Past transaction
        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Past - Should Remain",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(-5)
        });

        // Future transactions
        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -100m,
            Description = "Future - Should Be Deleted",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(5)
        });

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -75m,
            Description = "Also Future - Should Be Deleted",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(10)
        });

        // Act - User clears projected transactions
        await _transactionService.ClearProjectedTransactionsAsync();

        // Assert - Only past transaction should remain
        var remaining = await _transactionService.GetAllTransactionsAsync();
        Assert.Single(remaining);
        Assert.Equal("Past - Should Remain", remaining.First().Description);
    }

    [Fact]
    public async Task UserClearsProjectedTransactions_WithNoFutureTransactions_ShouldDoNothing()
    {
        // Arrange - User has only past transactions
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();

        await _transactionService.CreateTransactionAsync(new Transaction
        {
            AccountId = account.Id,
            CategoryId = category.Id,
            Amount = -50m,
            Description = "Past Transaction",
            TransactionType = "Expense",
            TransactionDate = DateTime.Today.AddDays(-5)
        });

        // Act - User clears projected transactions
        await _transactionService.ClearProjectedTransactionsAsync();

        // Assert - Past transaction should remain
        var remaining = await _transactionService.GetAllTransactionsAsync();
        Assert.Single(remaining);
    }

    #endregion

    #region Loan Integration

    [Fact]
    public async Task UserGeneratesProjectedTransactions_WithActiveLoans_ShouldCreateLoanPayments()
    {
        // Arrange - User has a loan with payment schedule
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);

        var loan = new LoanAccount
        {
            Id = 100,
            Name = "Auto Loan",
            Balance = -15000m,
            LoanBalance = 15000m,
            MonthlyPayment = 300m,
            InterestRate = 5.5m,
            PaymentDay = 15,
            PaymentAccountId = checking.Id
        };

        var payments = new List<LoanPayment>
        {
            new LoanPayment
            {
                PaymentNumber = 1,
                PaymentDate = DateTime.Today.AddDays(10),
                PaymentAmount = 300m,
                InterestPortion = 68.75m,
                PrincipalPortion = 231.25m,
                RemainingBalance = 14768.75m
            }
        };

        _mockLoanService.Setup(x => x.GetActiveLoansAsync())
            .ReturnsAsync(new List<LoanAccount> { loan });
        _mockLoanService.Setup(x => x.GetAmortizationScheduleAsync(loan.Id, It.IsAny<int>()))
            .ReturnsAsync(payments);

        // Act - User generates projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(30);

        // Assert - Should create loan payment transactions
        Assert.True(created >= 2, "Should create payment and loan credit transactions");

        var transactions = await _transactionService.GetTransactionsByAccountAsync(checking.Id);
        Assert.Contains(transactions, t => t.Amount < 0 && t.Description.Contains("Loan payment"));
    }

    #endregion

    #region Different Frequencies

    [Fact]
    public async Task UserGeneratesProjectedTransactions_WeeklyExpense_ShouldCreateMultiplePerMonth()
    {
        // Arrange - User has a weekly expense
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        await CreateExpenseAsync(category, account, "Groceries", 150m, "Weekly");

        // Act - User generates projected transactions for 30 days
        var created = await _transactionService.GenerateProjectedTransactionsAsync(30);

        // Assert - Should create ~4 transactions (weekly over 30 days)
        Assert.True(created >= 4, "Weekly expense should create at least 4 transactions in 30 days");
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_BiweeklyIncome_ShouldCreateCorrectCount()
    {
        // Arrange - User has a biweekly income (paycheck)
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        await CreateIncomeAsync(category, account, "Paycheck", 2000m, "Biweekly");

        // Act - User generates projected transactions for 60 days
        var created = await _transactionService.GenerateProjectedTransactionsAsync(60);

        // Assert - Should create ~4 transactions (biweekly over 60 days)
        Assert.True(created >= 4, "Biweekly income should create at least 4 transactions in 60 days");
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_QuarterlyExpense_ShouldCreateCorrectly()
    {
        // Arrange - User has a quarterly expense
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        await CreateExpenseAsync(category, account, "Insurance", 300m, "Quarterly");

        // Act - User generates projected transactions for 365 days
        var created = await _transactionService.GenerateProjectedTransactionsAsync(365);

        // Assert - Should create ~4 transactions (quarterly over a year)
        Assert.True(created >= 4, "Quarterly expense should create at least 4 transactions in a year");
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_YearlyExpense_ShouldCreateOnce()
    {
        // Arrange - User has a yearly expense
        var category = await CreateCategoryAsync();
        var account = await CreateCheckingAccountAsync();
        await CreateExpenseAsync(category, account, "Annual Subscription", 120m, "Yearly");

        // Act - User generates projected transactions for 365 days
        var created = await _transactionService.GenerateProjectedTransactionsAsync(365);

        // Assert - Should create 1 transaction (yearly)
        Assert.Equal(1, created);
    }

    #endregion

    #region Dynamic Transfer Calculations

    [Fact]
    public async Task UserHasTwoDynamicTransfersOnSameCard_DifferentDates_ShouldNotCauseExponentialGrowth()
    {
        // Arrange - User has a credit card with two dynamic payment transfers
        var category = await CreateCategoryAsync("Loan Repayment");
        var checking = await CreateCheckingAccountAsync("Checking", 10000m);

        var creditCard = new CreditCardAccount
        {
            Name = "Bilt Credit Card",
            Balance = -1000m,
            CurrentBalance = 1000m,
            StatementBalance = 1000m,
            CreditLimit = 5000m,
            PaymentDate = 15,
            StatementDay = 1,
            LastStatementDate = DateTime.Today.AddDays(-15)
        };
        creditCard = (CreditCardAccount)await _accountService.CreateAccountAsync(creditCard);

        // Add a small monthly recurring expense to the credit card (to create ongoing balances to pay)
        var monthlyExpense = new Expense
        {
            Name = "Monthly Subscription",
            Amount = 50m, // Small amount to avoid exponential growth
            CategoryId = category.Id,
            PaymentAccountId = creditCard.Id,
            StartDate = DateTime.Today.AddDays(5), // Charge 5 days from now
            Frequency = "Monthly",
            ExpenseType = "Variable",
            IsActive = true
        };
        await _unitOfWork.Expenses.AddAsync(monthlyExpense);
        await _unitOfWork.SaveChangesAsync();

        // Transfer A: Pay statement balance on 15th of next month (ensure it's in the future)
        var nextMonth = DateTime.Today.AddMonths(1);
        var transferA = new Transfer
        {
            Name = "Bilt Statement Payment",
            Amount = 0m, // Dynamic amount
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = creditCard.Id,
            StartDate = new DateTime(nextMonth.Year, nextMonth.Month, 15),
            Frequency = "Monthly",
            UseDynamicAmount = true,
            DynamicAmountType = "StatementBalance",
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transferA);
        await _unitOfWork.SaveChangesAsync();

        // Transfer B: Pay current balance on 25th of next month (ensure it's in the future)
        var transferB = new Transfer
        {
            Name = "Bilt Current Payment",
            Amount = 0m, // Dynamic amount
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = creditCard.Id,
            StartDate = new DateTime(nextMonth.Year, nextMonth.Month, 25),
            Frequency = "Monthly",
            UseDynamicAmount = true,
            DynamicAmountType = "CurrentBalance",
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transferB);
        await _unitOfWork.SaveChangesAsync();

        // Act - User generates 90 days of projected transactions
        var created = await _transactionService.GenerateProjectedTransactionsAsync(90);

        // Assert - Payments should not grow exponentially
        var allTransactions = (await _transactionService.GetAllTransactionsAsync())
            .Where(t => t.AccountId == creditCard.Id && t.Amount > 0) // Positive = payments
            .OrderBy(t => t.TransactionDate)
            .ToList();

        // Should have created at least 4 payments (2 per month * 2 months minimum)
        Assert.True(allTransactions.Count >= 4, $"Expected at least 4 payments, got {allTransactions.Count}");

        // Check that all payments are reasonable (not exponentially growing)
        foreach (var payment in allTransactions)
        {
            Assert.True(payment.Amount >= 0, $"Payment {payment.Id} should be positive, was {payment.Amount}");
            Assert.True(payment.Amount <= 2000m,
                $"Payment {payment.Id} on {payment.TransactionDate:yyyy-MM-dd} should be reasonable (<=$2000), was {payment.Amount}");
        }

        // Specifically check that the second occurrence of each transfer is not nonsensically large
        var nextMonthPayments = allTransactions
            .Where(t => t.TransactionDate.Month == DateTime.Today.AddMonths(1).Month)
            .ToList();

        if (nextMonthPayments.Any())
        {
            foreach (var payment in nextMonthPayments)
            {
                Assert.True(payment.Amount < 2000m,
                    $"Next month payment on {payment.TransactionDate:yyyy-MM-dd} should not be exponentially large, was {payment.Amount}");
            }
        }

        // Verify that NO payment is exponentially large
        // Group payments by month and verify totals are reasonable
        var paymentsByMonth = allTransactions
            .GroupBy(t => new { t.TransactionDate.Year, t.TransactionDate.Month })
            .Select(g => new { YearMonth = $"{g.Key.Year}-{g.Key.Month:00}", Total = g.Sum(t => t.Amount) })
            .OrderBy(g => g.YearMonth)
            .ToList();

        foreach (var monthGroup in paymentsByMonth)
        {
            // Each month's total payments should be reasonable (not exponentially growing)
            Assert.True(monthGroup.Total <= 2000m,
                $"Month {monthGroup.YearMonth} total payments ({monthGroup.Total}) should be reasonable (<=$2000)");
        }
    }

    [Fact]
    public async Task UserGeneratesProjectedTransactions_TwiceWithDynamicTransfers_ShouldProduceSameAmounts()
    {
        // Arrange - User has a credit card with dynamic payment
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking", 10000m);

        var creditCard = new CreditCardAccount
        {
            Name = "Test Card",
            Balance = -1000m,
            CurrentBalance = 1000m,
            StatementBalance = 1000m,
            CreditLimit = 5000m,
            PaymentDate = 15,
            StatementDay = 1,
            LastStatementDate = DateTime.Today.AddDays(-15)
        };
        creditCard = (CreditCardAccount)await _accountService.CreateAccountAsync(creditCard);

        var transfer = new Transfer
        {
            Name = "CC Payment",
            Amount = 0m,
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = creditCard.Id,
            StartDate = DateTime.Today,
            Frequency = "Monthly",
            UseDynamicAmount = true,
            DynamicAmountType = "CurrentBalance",
            IsActive = true
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();

        // Act - Generate first time
        await _transactionService.GenerateProjectedTransactionsAsync(90);
        var firstRun = (await _transactionService.GetAllTransactionsAsync())
            .Where(t => t.AccountId == creditCard.Id && t.TransferId == transfer.Id && t.Amount > 0)
            .Select(t => new { t.TransactionDate, t.Amount })
            .OrderBy(t => t.TransactionDate)
            .ToList();

        // Clear and regenerate
        await _transactionService.ClearProjectedTransactionsAsync();
        await _transactionService.GenerateProjectedTransactionsAsync(90);
        var secondRun = (await _transactionService.GetAllTransactionsAsync())
            .Where(t => t.AccountId == creditCard.Id && t.TransferId == transfer.Id && t.Amount > 0)
            .Select(t => new { t.TransactionDate, t.Amount })
            .OrderBy(t => t.TransactionDate)
            .ToList();

        // Assert - Should be identical
        Assert.Equal(firstRun.Count, secondRun.Count);
        for (int i = 0; i < firstRun.Count; i++)
        {
            Assert.Equal(firstRun[i].TransactionDate.Date, secondRun[i].TransactionDate.Date);
            Assert.Equal(firstRun[i].Amount, secondRun[i].Amount);
        }
    }

    #endregion
}
