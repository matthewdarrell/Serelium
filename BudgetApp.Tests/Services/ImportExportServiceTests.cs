using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

public class ImportExportServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ImportExportService _importExportService;

    public ImportExportServiceTests()
    {
        // Create in-memory database
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);

        _importExportService = new ImportExportService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task ExportAllDataAsync_WithCheckingAccount_ShouldSerializeCorrectly()
    {
        // Arrange
        var account = new CheckingAccount
        {
            Name = "Test Checking",
            Balance = 1000m,
            Description = "Test checking account",
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var json = await _importExportService.ExportAllDataAsync();

        // Assert
        Assert.NotNull(json);
        Assert.Contains("Test Checking", json);
        Assert.Contains("1000", json);
    }

    [Fact]
    public async Task ExportAllDataAsync_WithCreditCardAccount_ShouldSerializeCorrectly()
    {
        // Arrange
        var account = new CreditCardAccount
        {
            Name = "Test Credit Card",
            Balance = -500m,
            CreditLimit = 5000m,
            CurrentBalance = 500m,
            PaymentDate = 15,
            StatementDay = 1,
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var json = await _importExportService.ExportAllDataAsync();

        // Assert
        Assert.NotNull(json);
        Assert.Contains("Test Credit Card", json);
        Assert.Contains("creditLimit", json);
        Assert.Contains("5000", json);
        Assert.Contains("paymentDate", json);
    }

    [Fact]
    public async Task ExportAllDataAsync_WithSavingsAccount_ShouldSerializeCorrectly()
    {
        // Arrange
        var account = new SavingsAccount
        {
            Name = "Test Savings",
            Balance = 10000m,
            Description = "Test savings account",
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var json = await _importExportService.ExportAllDataAsync();

        // Assert
        Assert.NotNull(json);
        Assert.Contains("Test Savings", json);
        Assert.Contains("10000", json);
    }

    [Fact]
    public async Task ExportAllDataAsync_WithLoanAccount_ShouldSerializeCorrectly()
    {
        // Arrange
        var account = new LoanAccount
        {
            Name = "Test Loan",
            Balance = -20000m,
            Description = "Test loan account",
            IsActive = true
        };
        await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();

        // Act
        var json = await _importExportService.ExportAllDataAsync();

        // Assert
        Assert.NotNull(json);
        Assert.Contains("Test Loan", json);
        Assert.Contains("-20000", json);
    }

    [Fact]
    public async Task ExportAllDataAsync_WithAllAccountTypes_ShouldSerializeCorrectly()
    {
        // Arrange
        await _unitOfWork.Accounts.AddAsync(new CheckingAccount
        {
            Name = "Checking",
            Balance = 1000m,
            IsActive = true
        });

        await _unitOfWork.Accounts.AddAsync(new SavingsAccount
        {
            Name = "Savings",
            Balance = 5000m,
            IsActive = true
        });

        await _unitOfWork.Accounts.AddAsync(new CreditCardAccount
        {
            Name = "Credit Card",
            Balance = -500m,
            CreditLimit = 2000m,
            PaymentDate = 15,
            StatementDay = 1,
            IsActive = true
        });

        await _unitOfWork.Accounts.AddAsync(new LoanAccount
        {
            Name = "Car Loan",
            Balance = -15000m,
            IsActive = true
        });

        await _unitOfWork.SaveChangesAsync();

        // Act
        var json = await _importExportService.ExportAllDataAsync();

        // Assert
        Assert.NotNull(json);
        Assert.Contains("Checking", json);
        Assert.Contains("Savings", json);
        Assert.Contains("Credit Card", json);
        Assert.Contains("Car Loan", json);
    }

    [Fact]
    public async Task ImportAllDataAsync_WithCheckingAccount_ShouldDeserializeCorrectly()
    {
        // Arrange
        var exportData = new BudgetDataExport
        {
            ExportDate = DateTime.UtcNow,
            Version = "1.0",
            Accounts = new List<Account>
            {
                new CheckingAccount
                {
                    Name = "Imported Checking",
                    Balance = 2000m,
                    Description = "Imported account",
                    IsActive = true
                }
            },
            Expenses = new List<Expense>(),
            Incomes = new List<Income>(),
            Transfers = new List<Transfer>(),
            Summary = new ExportSummary
            {
                AccountCount = 1,
                TotalRecords = 1
            }
        };

        var json = JsonSerializer.Serialize(exportData, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new AccountPolymorphicConverter() }
        });

        // Act
        var count = await _importExportService.ImportAllDataAsync(json);

        // Assert
        var accounts = await _unitOfWork.Accounts.GetAllAsync();
        Assert.Single(accounts);
        var account = accounts.First();
        Assert.IsType<CheckingAccount>(account);
        Assert.Equal("Imported Checking", account.Name);
        Assert.Equal(2000m, account.Balance);
    }

    [Fact]
    public async Task ImportAllDataAsync_RemapsLoanPaymentAccountId_ToTheNewAccountId()
    {
        // The loan is listed before its paying account and the old IDs mean nothing in the new database.
        var exportData = new BudgetDataExport
        {
            ExportDate = DateTime.UtcNow,
            Version = "1.0",
            Accounts = new List<Account>
            {
                new LoanAccount
                {
                    Id = 10, Name = "Car Loan", Balance = -9000m, LoanBalance = 9000m,
                    MonthlyPayment = 300m, InterestRate = 6m, PaymentDay = 5,
                    PaymentAccountId = 20, IsActive = true
                },
                new CheckingAccount { Id = 20, Name = "Bills Checking", Balance = 1500m, IsActive = true },
                new LoanAccount
                {
                    Id = 30, Name = "Orphan Loan", Balance = -100m, LoanBalance = 100m,
                    MonthlyPayment = 50m, PaymentDay = 5, PaymentAccountId = 999, IsActive = true
                },
                new LoanAccount
                {
                    Id = 40, Name = "Manual Loan", Balance = -100m, LoanBalance = 100m,
                    MonthlyPayment = 50m, PaymentDay = 5, IsActive = true
                }
            },
            Expenses = new List<Expense>(),
            Incomes = new List<Income>(),
            Transfers = new List<Transfer>(),
            Summary = new ExportSummary { AccountCount = 4, TotalRecords = 4 }
        };
        var json = JsonSerializer.Serialize(exportData, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new AccountPolymorphicConverter() }
        });

        await _importExportService.ImportAllDataAsync(json);

        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var checking = Assert.Single(accounts.OfType<CheckingAccount>());
        var carLoan = accounts.OfType<LoanAccount>().Single(l => l.Name == "Car Loan");
        Assert.NotEqual(20, checking.Id);
        Assert.Equal(checking.Id, carLoan.PaymentAccountId);
        Assert.Null(accounts.OfType<LoanAccount>().Single(l => l.Name == "Orphan Loan").PaymentAccountId);
        Assert.Null(accounts.OfType<LoanAccount>().Single(l => l.Name == "Manual Loan").PaymentAccountId);
    }

    [Fact]
    public async Task RoundTrip_ExportThenImport_KeepsLoanPayingFromTheSameAccount()
    {
        var checking = new CheckingAccount { Name = "Bills Checking", Balance = 1500m, IsActive = true };
        await _unitOfWork.Accounts.AddAsync(checking);
        await _unitOfWork.SaveChangesAsync();
        await _unitOfWork.Accounts.AddAsync(new LoanAccount
        {
            Name = "Car Loan", Balance = -9000m, LoanBalance = 9000m, MonthlyPayment = 300m,
            InterestRate = 6m, PaymentDay = 5, PaymentAccountId = checking.Id, IsActive = true
        });
        await _unitOfWork.SaveChangesAsync();

        var json = await _importExportService.ExportAllDataAsync();
        await _importExportService.ImportAllDataAsync(json);

        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var importedChecking = Assert.Single(accounts.OfType<CheckingAccount>());
        var importedLoan = Assert.Single(accounts.OfType<LoanAccount>());
        Assert.NotEqual(checking.Id, importedChecking.Id);
        Assert.Equal(importedChecking.Id, importedLoan.PaymentAccountId);
        Assert.Equal(300m, importedLoan.MonthlyPayment);
        Assert.Equal(9000m, importedLoan.LoanBalance);
    }

    [Fact]
    public async Task ImportAllDataAsync_WithCreditCardAccount_ShouldDeserializeCorrectly()
    {
        // Arrange
        var exportData = new BudgetDataExport
        {
            ExportDate = DateTime.UtcNow,
            Version = "1.0",
            Accounts = new List<Account>
            {
                new CreditCardAccount
                {
                    Name = "Imported Credit Card",
                    Balance = -1000m,
                    CreditLimit = 5000m,
                    CurrentBalance = 1000m,
                    PaymentDate = 20,
                    StatementDay = 5,
                    IsActive = true
                }
            },
            Expenses = new List<Expense>(),
            Incomes = new List<Income>(),
            Transfers = new List<Transfer>(),
            Summary = new ExportSummary
            {
                AccountCount = 1,
                TotalRecords = 1
            }
        };

        var json = JsonSerializer.Serialize(exportData, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new AccountPolymorphicConverter() }
        });

        // Act
        var count = await _importExportService.ImportAllDataAsync(json);

        // Assert
        var accounts = await _unitOfWork.Accounts.GetAllAsync();
        Assert.Single(accounts);
        var account = accounts.First();
        Assert.IsType<CreditCardAccount>(account);
        var creditCard = account as CreditCardAccount;
        Assert.NotNull(creditCard);
        Assert.Equal("Imported Credit Card", creditCard.Name);
        Assert.Equal(5000m, creditCard.CreditLimit);
        Assert.Equal(20, creditCard.PaymentDate);
    }

    [Fact]
    public async Task ImportAllDataAsync_WithSavingsAccount_ShouldDeserializeCorrectly()
    {
        // Arrange
        var exportData = new BudgetDataExport
        {
            ExportDate = DateTime.UtcNow,
            Version = "1.0",
            Accounts = new List<Account>
            {
                new SavingsAccount
                {
                    Name = "Emergency Savings",
                    Balance = 15000m,
                    Description = "Emergency fund",
                    IsActive = true
                }
            },
            Expenses = new List<Expense>(),
            Incomes = new List<Income>(),
            Transfers = new List<Transfer>(),
            Summary = new ExportSummary
            {
                AccountCount = 1,
                TotalRecords = 1
            }
        };

        var json = JsonSerializer.Serialize(exportData, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new AccountPolymorphicConverter() }
        });

        // Act
        var count = await _importExportService.ImportAllDataAsync(json);

        // Assert
        var accounts = await _unitOfWork.Accounts.GetAllAsync();
        Assert.Single(accounts);
        var account = accounts.First();
        Assert.IsType<SavingsAccount>(account);
        Assert.Equal("Emergency Savings", account.Name);
        Assert.Equal(15000m, account.Balance);
    }

    [Fact]
    public async Task RoundTrip_ExportThenImport_ShouldPreserveData()
    {
        // Arrange - Create test data
        await _unitOfWork.Accounts.AddAsync(new CheckingAccount
        {
            Name = "Main Checking",
            Balance = 3000m,
            IsActive = true
        });

        await _unitOfWork.Accounts.AddAsync(new CreditCardAccount
        {
            Name = "Visa Card",
            Balance = -750m,
            CreditLimit = 10000m,
            PaymentDate = 25,
            StatementDay = 20,
            IsActive = true
        });

        await _unitOfWork.SaveChangesAsync();

        var checking = (await _unitOfWork.Accounts.GetAllAsync()).First();

        // Create category for expenses
        var category = new Category { Name = "Housing", IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();

        await _unitOfWork.Expenses.AddAsync(new Expense
        {
            Name = "Rent",
            Amount = 1500m,
            Frequency = "Monthly",
            StartDate = new DateTime(2025, 1, 1),
            CategoryId = category.Id,
            PaymentAccountId = checking.Id,
            IsActive = true,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "BILT CARD HOUSING"
        });

        await _unitOfWork.Incomes.AddAsync(new Income
        {
            Name = "Salary",
            Amount = 5000m,
            Frequency = "Monthly",
            StartDate = new DateTime(2025, 1, 1),
            DepositAccountId = checking.Id,
            IsActive = true
        });

        await _unitOfWork.SaveChangesAsync();

        // Verify data was created
        var expensesBeforeExport = await _unitOfWork.Expenses.GetAllAsync();
        var incomesBeforeExport = await _unitOfWork.Incomes.GetAllAsync();
        Assert.Single(expensesBeforeExport);
        Assert.Single(incomesBeforeExport);

        // Act - Export
        var exportJson = await _importExportService.ExportAllDataAsync();

        // Verify export contains data
        Assert.Contains("Rent", exportJson);
        Assert.Contains("Salary", exportJson);
        Assert.Contains("\"amountPolicy\": \"Fixed\"", exportJson);
        Assert.Contains("BILT CARD HOUSING", exportJson);

        // Clear database
        var allAccounts = await _unitOfWork.Accounts.GetAllAsync();
        foreach (var account in allAccounts)
        {
            await _unitOfWork.Accounts.DeleteAsync(account.Id);
        }
        await _unitOfWork.SaveChangesAsync();

        // Act - Import
        await _importExportService.ImportAllDataAsync(exportJson);

        // Assert
        var importedAccounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        Assert.Equal(2, importedAccounts.Count);

        var importedExpenses = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        Assert.Single(importedExpenses);
        Assert.Equal("Rent", importedExpenses[0].Name);
        Assert.Equal(1500m, importedExpenses[0].Amount);
        Assert.Equal(AmountPolicies.Fixed, importedExpenses[0].AmountPolicy);
        Assert.Equal("BILT CARD HOUSING", importedExpenses[0].MatchAlias);

        var importedIncomes = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        Assert.Single(importedIncomes);
        Assert.Equal("Salary", importedIncomes[0].Name);
        Assert.Equal(5000m, importedIncomes[0].Amount);
    }

    [Fact]
    public async Task AccountPolymorphicConverter_WithRawCreditCardJson_ShouldDeserialize()
    {
        // Arrange - This simulates the exact JSON structure from export
        var json = @"{
  ""accounts"": [
    {
      ""creditLimit"": 5000,
      ""currentBalance"": 500,
      ""paymentDate"": 15,
      ""statementDay"": 1,
      ""autoPay"": false,
      ""fixedRemaining"": 0,
      ""flexibleRemaining"": 0,
      ""paymentsPending"": 0,
      ""projectedBalance"": 0,
      ""id"": 0,
      ""name"": ""Test Credit Card"",
      ""balance"": -500,
      ""description"": null,
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null
    }
  ],
  ""expenses"": [],
  ""incomes"": [],
  ""transfers"": [],
  ""exportDate"": ""2025-01-01T00:00:00Z"",
  ""version"": ""1.0"",
  ""summary"": {
    ""accountCount"": 1,
    ""expenseCount"": 0,
    ""incomeCount"": 0,
    ""transferCount"": 0,
    ""totalRecords"": 1
  }
}";

        // Act
        var count = await _importExportService.ImportAllDataAsync(json);

        // Assert
        var accounts = await _unitOfWork.Accounts.GetAllAsync();
        Assert.Single(accounts);
        var account = accounts.First();
        Assert.IsType<CreditCardAccount>(account);
        var creditCard = account as CreditCardAccount;
        Assert.NotNull(creditCard);
        Assert.Equal("Test Credit Card", creditCard.Name);
        Assert.Equal(5000m, creditCard.CreditLimit);
        Assert.Equal(15, creditCard.PaymentDate);
    }

    [Fact]
    public async Task ImportAllDataAsync_WithCompleteDataset_ShouldImportAll()
    {
        // Arrange
        var checking = new CheckingAccount { Name = "Checking", Balance = 1000m, IsActive = true };
        var savings = new SavingsAccount { Name = "Savings", Balance = 5000m, IsActive = true };
        var creditCard = new CreditCardAccount
        {
            Name = "Credit",
            Balance = -500m,
            CreditLimit = 2000m,
            PaymentDate = 15,
            StatementDay = 1,
            IsActive = true
        };

        await _unitOfWork.Accounts.AddAsync(checking);
        await _unitOfWork.Accounts.AddAsync(savings);
        await _unitOfWork.Accounts.AddAsync(creditCard);
        await _unitOfWork.SaveChangesAsync();

        var checkingId = checking.Id;
        var savingsId = savings.Id;

        // Create category for expenses
        var category = new Category { Name = "Housing", IsActive = true };
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();

        var expense = new Expense
        {
            Name = "Rent",
            Amount = 1500m,
            Frequency = "Monthly",
            StartDate = new DateTime(2025, 1, 1),
            CategoryId = category.Id,
            PaymentAccountId = checkingId,
            IsActive = true
        };

        var income = new Income
        {
            Name = "Salary",
            Amount = 5000m,
            Frequency = "Monthly",
            StartDate = new DateTime(2025, 1, 1),
            DepositAccountId = checkingId,
            IsActive = true
        };

        var transfer = new Transfer
        {
            Name = "Savings Transfer",
            Amount = 500m,
            Frequency = "Monthly",
            StartDate = new DateTime(2025, 1, 1),
            FromAccountId = checkingId,
            ToAccountId = savingsId,
            IsActive = true
        };

        await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();

        // Export
        var json = await _importExportService.ExportAllDataAsync();

        // Clear database
        foreach (var acc in await _unitOfWork.Accounts.GetAllAsync())
            await _unitOfWork.Accounts.DeleteAsync(acc.Id);
        await _unitOfWork.SaveChangesAsync();

        // Act - Import
        await _importExportService.ImportAllDataAsync(json);

        // Assert
        Assert.Equal(3, (await _unitOfWork.Accounts.GetAllAsync()).Count());
        Assert.Single(await _unitOfWork.Expenses.GetAllAsync());
        Assert.Single(await _unitOfWork.Incomes.GetAllAsync());
        Assert.Single(await _unitOfWork.Transfers.GetAllAsync());
    }
}
