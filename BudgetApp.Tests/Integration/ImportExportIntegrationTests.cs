using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace BudgetApp.Tests.Integration;

public class ImportExportIntegrationTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly Mock<ITransactionService> _transactionServiceMock;
    private readonly ImportExportService _importExportService;

    public ImportExportIntegrationTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _transactionServiceMock = new Mock<ITransactionService>();
        _transactionServiceMock
            .Setup(x => x.GenerateProjectedTransactionsAsync(It.IsAny<int>()))
            .ReturnsAsync(0);

        _importExportService = new ImportExportService(_unitOfWork, _transactionServiceMock.Object);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task RealExportFile_WithAllAccountTypes_ShouldImportSuccessfully()
    {
        // Arrange - This is a real export file structure from the application
        var realExportJson = @"{
  ""exportDate"": ""2025-11-13T23:00:00Z"",
  ""version"": ""1.0"",
  ""categories"": [
    {
      ""id"": 1,
      ""name"": ""Housing"",
      ""description"": ""Housing expenses"",
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z""
    }
  ],
  ""accounts"": [
    {
      ""id"": 1,
      ""name"": ""Main Checking"",
      ""balance"": 2500.50,
      ""description"": ""Primary checking account"",
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null
    },
    {
      ""creditLimit"": 5000.00,
      ""currentBalance"": 1250.00,
      ""paymentDate"": 15,
      ""statementDay"": 1,
      ""autoPay"": false,
      ""fixedRemaining"": 0,
      ""flexibleRemaining"": 0,
      ""paymentsPending"": 0,
      ""projectedBalance"": 0,
      ""id"": 2,
      ""name"": ""Chase Freedom"",
      ""balance"": -1250.00,
      ""description"": ""Credit card"",
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null
    },
    {
      ""id"": 3,
      ""name"": ""Emergency Savings"",
      ""balance"": 10000.00,
      ""description"": ""Emergency fund"",
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null
    }
  ],
  ""expenses"": [
    {
      ""id"": 1,
      ""name"": ""Rent"",
      ""description"": ""Monthly rent"",
      ""amount"": 1500.00,
      ""startDate"": ""2025-01-01T00:00:00Z"",
      ""endDate"": null,
      ""frequency"": ""Monthly"",
      ""expenseType"": ""Fixed"",
      ""autoPay"": true,
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null,
      ""categoryId"": 1,
      ""paymentAccountId"": 1
    }
  ],
  ""incomes"": [
    {
      ""id"": 1,
      ""name"": ""Salary"",
      ""description"": ""Monthly salary"",
      ""amount"": 5000.00,
      ""startDate"": ""2025-01-01T00:00:00Z"",
      ""endDate"": null,
      ""frequency"": ""Monthly"",
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null,
      ""categoryId"": 1,
      ""depositAccountId"": 1
    }
  ],
  ""transfers"": [
    {
      ""id"": 1,
      ""name"": ""Savings Transfer"",
      ""description"": ""Monthly savings"",
      ""amount"": 500.00,
      ""startDate"": ""2025-01-01T00:00:00Z"",
      ""endDate"": null,
      ""frequency"": ""Monthly"",
      ""isActive"": true,
      ""createdDate"": ""2025-01-01T00:00:00Z"",
      ""updatedDate"": null,
      ""categoryId"": 1,
      ""fromAccountId"": 1,
      ""toAccountId"": 3
    }
  ],
  ""summary"": {
    ""categoryCount"": 1,
    ""accountCount"": 3,
    ""expenseCount"": 1,
    ""incomeCount"": 1,
    ""transferCount"": 1,
    ""totalRecords"": 7
  }
}";

        // Act
        var transactionsCreated = await _importExportService.ImportAllDataAsync(realExportJson);

        // Assert - Verify all accounts imported correctly
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        Assert.Equal(3, accounts.Count);

        // Verify account types
        var checking = accounts.FirstOrDefault(a => a.Name == "Main Checking");
        Assert.NotNull(checking);
        Assert.IsType<BudgetApp.Core.Entities.CheckingAccount>(checking);
        Assert.Equal(2500.50m, checking.Balance);

        var creditCard = accounts.FirstOrDefault(a => a.Name == "Chase Freedom");
        Assert.NotNull(creditCard);
        Assert.IsType<BudgetApp.Core.Entities.CreditCardAccount>(creditCard);
        var cc = creditCard as BudgetApp.Core.Entities.CreditCardAccount;
        Assert.NotNull(cc);
        Assert.Equal(5000m, cc.CreditLimit);
        Assert.Equal(15, cc.PaymentDate);

        var savings = accounts.FirstOrDefault(a => a.Name == "Emergency Savings");
        Assert.NotNull(savings);
        Assert.IsType<BudgetApp.Core.Entities.SavingsAccount>(savings);
        Assert.Equal(10000m, savings.Balance);

        // Verify expenses, incomes, transfers imported
        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        Assert.Single(expenses);
        Assert.Equal("Rent", expenses[0].Name);
        Assert.Equal(1500m, expenses[0].Amount);
        // Verify FK references exist
        Assert.NotNull(expenses[0].PaymentAccountId);
        Assert.Contains(accounts, a => a.Id == expenses[0].PaymentAccountId);

        var incomes = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        Assert.Single(incomes);
        Assert.Equal("Salary", incomes[0].Name);
        Assert.Equal(5000m, incomes[0].Amount);
        // Verify CategoryId FK was remapped and exists
        var categories = (await _unitOfWork.Categories.GetAllAsync()).ToList();
        Assert.Contains(categories, c => c.Id == incomes[0].CategoryId);

        var transfers = (await _unitOfWork.Transfers.GetAllAsync()).ToList();
        Assert.Single(transfers);
        Assert.Equal("Savings Transfer", transfers[0].Name);
        Assert.Equal(500m, transfers[0].Amount);
        // Verify CategoryId FK was remapped and exists
        Assert.Contains(categories, c => c.Id == transfers[0].CategoryId);
    }

    [Fact]
    public async Task RealExportFile_WithMixedCase_ShouldHandleCamelCase()
    {
        // Arrange - Test that camelCase property names work
        var jsonWithCamelCase = @"{
  ""exportDate"": ""2025-11-13T23:00:00Z"",
  ""version"": ""1.0"",
  ""accounts"": [
    {
      ""creditLimit"": 2000,
      ""currentBalance"": 500,
      ""paymentDate"": 20,
      ""statementDay"": 15,
      ""id"": 1,
      ""name"": ""Test Card"",
      ""balance"": -500,
      ""isActive"": true
    }
  ],
  ""expenses"": [],
  ""incomes"": [],
  ""transfers"": [],
  ""summary"": {
    ""accountCount"": 1,
    ""expenseCount"": 0,
    ""incomeCount"": 0,
    ""transferCount"": 0,
    ""totalRecords"": 1
  }
}";

        // Act
        await _importExportService.ImportAllDataAsync(jsonWithCamelCase);

        // Assert
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        Assert.Single(accounts);
        Assert.IsType<BudgetApp.Core.Entities.CreditCardAccount>(accounts[0]);
    }

    [Fact]
    public async Task RealExportFile_WithOnlyCheckingAccount_ShouldImport()
    {
        // Arrange - Simplest case: just a checking account
        var simpleJson = @"{
  ""exportDate"": ""2025-11-13T00:00:00Z"",
  ""version"": ""1.0"",
  ""accounts"": [
    {
      ""id"": 1,
      ""name"": ""Simple Checking"",
      ""balance"": 1000,
      ""isActive"": true
    }
  ],
  ""expenses"": [],
  ""incomes"": [],
  ""transfers"": [],
  ""summary"": {
    ""accountCount"": 1,
    ""totalRecords"": 1
  }
}";

        // Act
        await _importExportService.ImportAllDataAsync(simpleJson);

        // Assert
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        Assert.Single(accounts);
        Assert.Equal("Simple Checking", accounts[0].Name);
        Assert.Equal(1000m, accounts[0].Balance);
    }
}
