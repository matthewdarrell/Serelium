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
/// Tests for TransferService following user-centric testing philosophy
/// Tests model real-world user behavior and workflows
/// </summary>
public class TransferServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TransferService _transferService;
    private readonly CategoryService _categoryService;
    private readonly AccountService _accountService;

    public TransferServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _transferService = new TransferService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
        _categoryService = new CategoryService(_unitOfWork, new PlanContextService());
        _accountService = new AccountService(_unitOfWork, new PlanContextService(), new PlanOverlayService());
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

    private async Task<CheckingAccount> CreateCheckingAccountAsync(string name = "Test Checking", decimal balance = 5000m)
    {
        var account = new CheckingAccount
        {
            Name = name,
            Balance = balance,
            Description = "Test checking account"
        };
        return (CheckingAccount)await _accountService.CreateAccountAsync(account);
    }

    private async Task<Transfer> CreateTransferAsync(
        Category category,
        Account? fromAccount = null,
        Account? toAccount = null,
        string name = "Test Transfer",
        decimal amount = 500m,
        string frequency = "Monthly")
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
        return await _transferService.CreateTransferAsync(transfer);
    }

    #endregion

    #region CRUD Operations

    [Fact]
    public async Task UserCreatesTransfer_BetweenAccounts_ShouldSucceed()
    {
        // Arrange - User wants to set up automatic savings transfer
        var category = await CreateCategoryAsync("Savings");
        var checking = await CreateCheckingAccountAsync("Checking", 5000m);
        var savings = await CreateCheckingAccountAsync("Savings", 1000m);
        var transfer = new Transfer
        {
            Name = "Monthly Savings",
            Amount = 500m,
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = savings.Id,
            StartDate = DateTime.Today,
            Frequency = "Monthly"
        };

        // Act - User creates the transfer
        var created = await _transferService.CreateTransferAsync(transfer);

        // Assert - Transfer should be created with UTC timestamp
        Assert.True(created.Id > 0);
        Assert.Equal(DateTimeKind.Utc, created.CreatedDate.Kind);
        Assert.True(created.IsActive);
        Assert.Equal("Monthly Savings", created.Name);
        Assert.Equal(500m, created.Amount);
        Assert.Equal(checking.Id, created.FromAccountId);
        Assert.Equal(savings.Id, created.ToAccountId);
    }

    [Fact]
    public async Task UserCreatesTransfer_WithDynamicAmount_ShouldSetProperties()
    {
        // Arrange - User wants to pay credit card statement balance
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAsync();
        var transfer = new Transfer
        {
            Name = "CC Payment",
            Amount = 0m, // Dynamic amount
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = card.Id,
            UseDynamicAmount = true,
            DynamicAmountType = "StatementBalance",
            StartDate = DateTime.Today,
            Frequency = "Monthly"
        };

        // Act - User creates the transfer
        var created = await _transferService.CreateTransferAsync(transfer);

        // Assert - Dynamic amount properties should be set
        Assert.True(created.UseDynamicAmount);
        Assert.Equal("StatementBalance", created.DynamicAmountType);
    }

    [Fact]
    public async Task UserViewsAllTransfers_AfterCreatingSeveral_ShouldSeeAll()
    {
        // Arrange - User creates multiple transfers
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        await CreateTransferAsync(category, checking, name: "Savings Transfer");
        await CreateTransferAsync(category, checking, name: "Investment Transfer");
        await CreateTransferAsync(category, checking, name: "CC Payment");

        // Act - User views all transfers
        var transfers = await _transferService.GetAllTransfersAsync();

        // Assert - User should see all 3 transfers
        Assert.Equal(3, transfers.Count());
    }

    [Fact]
    public async Task UserGetsTransferById_ThatExists_ShouldReturnTransfer()
    {
        // Arrange - User has a specific transfer
        var category = await CreateCategoryAsync();
        var created = await CreateTransferAsync(category, name: "Weekly Savings", amount: 100m);

        // Act - User looks up the transfer by ID
        var result = await _transferService.GetTransferByIdAsync(created.Id);

        // Assert - Should return the transfer
        Assert.NotNull(result);
        Assert.Equal("Weekly Savings", result.Name);
        Assert.Equal(100m, result.Amount);
    }

    [Fact]
    public async Task UserGetsTransferById_ThatDoesNotExist_ShouldReturnNull()
    {
        // Act - User looks up a non-existent transfer
        var result = await _transferService.GetTransferByIdAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    [Fact]
    public async Task UserUpdatesTransfer_ChangingAccounts_ShouldPersist()
    {
        // Arrange - User has an existing transfer
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking");
        var savings = await CreateCheckingAccountAsync("Savings");
        var newSavings = await CreateCheckingAccountAsync("New Savings");
        var transfer = await CreateTransferAsync(category, checking, savings, "Savings Transfer");

        // Act - User changes destination account
        transfer.ToAccountId = newSavings.Id;
        var updated = await _transferService.UpdateTransferAsync(transfer);

        // Assert - Changes should persist with UpdatedDate
        Assert.Equal(newSavings.Id, updated.ToAccountId);
        Assert.NotNull(updated.UpdatedDate);
        Assert.Equal(DateTimeKind.Utc, updated.UpdatedDate.Value.Kind);
    }

    [Fact]
    public async Task UserUpdatesTransfer_ThatDoesNotExist_ShouldThrowException()
    {
        // Arrange - User tries to update a non-existent transfer
        var fakeTransfer = new Transfer
        {
            Id = 99999,
            Name = "Fake Transfer",
            Amount = 500m
        };

        // Act & Assert - Should throw exception
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _transferService.UpdateTransferAsync(fakeTransfer)
        );
        Assert.Contains("not found", exception.Message);
    }

    [Fact]
    public async Task UserDeletesTransfer_ShouldRemove()
    {
        // Arrange - User has a transfer they want to remove
        var category = await CreateCategoryAsync();
        var transfer = await CreateTransferAsync(category);

        // Act - User deletes the transfer
        await _transferService.DeleteTransferAsync(transfer.Id);

        // Assert - Transfer should be removed
        var result = await _transferService.GetTransferByIdAsync(transfer.Id);
        Assert.Null(result);
    }

    #endregion

    #region Queries

    [Fact]
    public async Task UserViewsActiveTransfers_ShouldOnlyShowActive()
    {
        // Arrange - User has active and deleted transfers
        var category = await CreateCategoryAsync();
        await CreateTransferAsync(category, name: "Active Transfer");
        var toDelete = await CreateTransferAsync(category, name: "To Be Deleted");
        await _transferService.DeleteTransferAsync(toDelete.Id);

        // Act - User views active transfers
        var activeTransfers = await _transferService.GetActiveTransfersAsync();

        // Assert - Should only show active transfers
        Assert.Single(activeTransfers);
        Assert.Equal("Active Transfer", activeTransfers.First().Name);
    }

    [Fact]
    public async Task UserViewsUpcomingTransfers_ShouldShowWithinDaysAhead()
    {
        // Arrange - Use yesterday as StartDate so NextDueDate always falls within 31 days
        // (any calendar month is at most 31 days, so today-1+1month <= today+30 always)
        var category = await CreateCategoryAsync();
        await _transferService.CreateTransferAsync(new Transfer
        {
            Name = "Upcoming Transfer",
            Amount = 500m,
            CategoryId = category.Id,
            StartDate = DateTime.Today.AddDays(-1),
            Frequency = "Monthly",
            IsActive = true
        });

        // Act - User views upcoming transfers for next 31 days
        var upcoming = await _transferService.GetUpcomingTransfersAsync(31);

        // Assert - Should include transfers due within 31 days
        Assert.NotEmpty(upcoming);
    }

    #endregion

    #region Transfer With Transactions

    [Fact]
    public async Task UserGetsTransferWithTransactions_ShouldIncludeTransactionHistory()
    {
        // Arrange - User has a transfer
        var category = await CreateCategoryAsync();
        var transfer = await CreateTransferAsync(category);

        // Act - User views transfer with transactions
        var transferWithTransactions = await _transferService.GetTransferWithTransactionsAsync(transfer.Id);

        // Assert - Should return transfer (empty transactions since we didn't create any)
        Assert.NotNull(transferWithTransactions);
        Assert.Empty(transferWithTransactions.Transactions);
    }

    [Fact]
    public async Task UserGetsTransferWithTransactions_ForNonExistentTransfer_ShouldReturnNull()
    {
        // Act - User tries to get non-existent transfer with transactions
        var result = await _transferService.GetTransferWithTransactionsAsync(99999);

        // Assert - Should return null
        Assert.Null(result);
    }

    #endregion

    #region Delete All

    [Fact]
    public async Task UserDeletesAllTransfers_ShouldClearAll()
    {
        // Arrange - User has multiple transfers
        var category = await CreateCategoryAsync();
        await CreateTransferAsync(category, name: "Transfer 1");
        await CreateTransferAsync(category, name: "Transfer 2");
        await CreateTransferAsync(category, name: "Transfer 3");

        // Act - User deletes all transfers
        var deletedCount = await _transferService.DeleteAllTransfersAsync();

        // Assert - All transfers should be deleted
        Assert.Equal(3, deletedCount);
        var remaining = await _transferService.GetAllTransfersAsync();
        Assert.Empty(remaining);
    }

    #endregion

    #region Dynamic Amount Validation

    private async Task<CreditCardAccount> CreateCreditCardAsync(string name = "Visa") =>
        (CreditCardAccount)await _accountService.CreateAccountAsync(new CreditCardAccount
        {
            Name = name,
            CreditLimit = 5000m,
            CurrentBalance = 900m,
            Balance = 4100m,
            StatementDay = 1,
            PaymentDate = 15
        });

    private static Transfer DynamicTransfer(int categoryId, int? fromId, int? toId) => new()
    {
        Name = "Pay card",
        Amount = 0m,
        CategoryId = categoryId,
        FromAccountId = fromId,
        ToAccountId = toId,
        StartDate = DateTime.Today,
        Frequency = "Monthly",
        UseDynamicAmount = true,
        DynamicAmountType = "CurrentBalance"
    };

    [Fact]
    public async Task UserCreatesDynamicTransfer_ToCreditCard_ShouldSucceed()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();
        var card = await CreateCreditCardAsync();

        var created = await _transferService.CreateTransferAsync(DynamicTransfer(category.Id, checking.Id, card.Id));

        Assert.True(created.Id > 0);
        Assert.True(created.UseDynamicAmount);
    }

    [Fact]
    public async Task UserCreatesDynamicTransfer_ToCheckingAccount_IsRejected_AndNothingIsSaved()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking");
        var savings = await CreateCheckingAccountAsync("Savings");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _transferService.CreateTransferAsync(DynamicTransfer(category.Id, checking.Id, savings.Id)));

        Assert.Contains("credit card", ex.Message);
        Assert.Empty(await _transferService.GetAllTransfersAsync());
    }

    [Fact]
    public async Task UserCreatesDynamicTransfer_WithoutToAccount_IsRejected()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _transferService.CreateTransferAsync(DynamicTransfer(category.Id, checking.Id, null)));
    }

    [Fact]
    public async Task UserCreatesFixedTransfer_ToCheckingAccount_ShouldStillSucceed()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking");
        var savings = await CreateCheckingAccountAsync("Savings");

        var created = await CreateTransferAsync(category, checking, savings);

        Assert.True(created.Id > 0);
    }

    [Fact]
    public async Task UserTurnsFixedTransferDynamic_WhileToAccountIsNotACard_IsRejected()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking");
        var savings = await CreateCheckingAccountAsync("Savings");
        var transfer = await CreateTransferAsync(category, checking, savings);

        var incoming = new Transfer
        {
            Id = transfer.Id, Name = transfer.Name, Amount = transfer.Amount, CategoryId = category.Id,
            FromAccountId = checking.Id, ToAccountId = savings.Id, StartDate = transfer.StartDate,
            Frequency = transfer.Frequency, IsActive = true,
            UseDynamicAmount = true, DynamicAmountType = "StatementBalance"
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _transferService.UpdateTransferAsync(incoming));
        Assert.False((await _transferService.GetTransferByIdAsync(transfer.Id))!.UseDynamicAmount);
    }

    [Fact]
    public async Task UserRepointsDynamicCardPayment_ToNonCard_IsRejected_AndToAnotherCard_Succeeds()
    {
        var category = await CreateCategoryAsync();
        var checking = await CreateCheckingAccountAsync("Checking");
        var card = await CreateCreditCardAsync("Visa");
        var otherCard = await CreateCreditCardAsync("Amex");
        var transfer = await _transferService.CreateTransferAsync(DynamicTransfer(category.Id, checking.Id, card.Id));

        transfer.ToAccountId = checking.Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _transferService.UpdateTransferAsync(transfer));

        transfer.ToAccountId = otherCard.Id;
        var updated = await _transferService.UpdateTransferAsync(transfer);
        Assert.Equal(otherCard.Id, updated.ToAccountId);
    }

    #endregion
}
