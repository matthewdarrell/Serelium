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

public class DynamicTransferAmountResolverTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly AccountService _accountService;
    private readonly CategoryService _categoryService;
    private readonly DynamicTransferAmountResolver _resolver;

    public DynamicTransferAmountResolverTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        var plan = new PlanContextService();
        _accountService = new AccountService(_unitOfWork, plan, new PlanOverlayService());
        _categoryService = new CategoryService(_unitOfWork, plan);
        _resolver = new DynamicTransferAmountResolver(new ProjectionService(_unitOfWork, plan));
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task StatementBalance_ResolvesNextProjectedStatementAmount()
    {
        var (checking, card, category) = await SeedCardAsync(currentDebt: 2460m, statement: 2100m);
        var transfer = await AddDynamicAsync(category.Id, checking.Id, card.Id, "StatementBalance", DateTime.UtcNow.Date.AddDays(6));

        var resolved = await _resolver.ResolveAsync(transfer);

        Assert.True(resolved.IsResolved);
        Assert.Equal(2100m, resolved.ResolvedNextAmount);
        Assert.Equal("Statement balance", resolved.ModeLabel);
        Assert.StartsWith("Statement balance ·", resolved.DisplayText);
        Assert.Contains("2,100.00", resolved.DisplayText);
        Assert.NotNull(resolved.ResolvedNextDate);
    }

    [Fact]
    public async Task CurrentBalance_ResolvesNextProjectedDebt()
    {
        var (checking, card, category) = await SeedCardAsync(currentDebt: 2460m, statement: 2100m);
        var transfer = await AddDynamicAsync(category.Id, checking.Id, card.Id, "CurrentBalance", DateTime.UtcNow.Date.AddDays(4));

        var resolved = await _resolver.ResolveAsync(transfer);

        Assert.True(resolved.IsResolved);
        Assert.Equal(2460m, resolved.ResolvedNextAmount);
        Assert.Equal("Current balance", resolved.ModeLabel);
        Assert.Contains("Current balance ·", resolved.DisplayText);
    }

    [Fact]
    public async Task MultiplePaymentsToOneCard_EachGetsItsOwnWalkAmount()
    {
        var (checking, card, category) = await SeedCardAsync(currentDebt: 2460m, statement: 2100m);
        var today = DateTime.UtcNow.Date;
        var statementPay = await AddDynamicAsync(category.Id, checking.Id, card.Id, "StatementBalance", today.AddDays(5), "Statement pay");
        var currentPay = await AddDynamicAsync(category.Id, checking.Id, card.Id, "CurrentBalance", today.AddDays(12), "Current pay");

        var map = await _resolver.ResolveManyAsync([statementPay, currentPay]);

        Assert.Equal(2100m, map[statementPay.Id].ResolvedNextAmount);
        // The earlier statement payment clears $2,100 of the $2,460 debt, so the later
        // current-balance payment is the remaining $360, not a second copy of today's debt.
        Assert.Equal(360m, map[currentPay.Id].ResolvedNextAmount);
    }

    [Fact]
    public async Task UnresolvableDynamicTransfer_FallsBackToModeLabel()
    {
        var checking = await CreateCheckingAsync();
        var other = await CreateCheckingAsync("Other");
        var category = await CreateCategoryAsync();
        var transfer = new Transfer
        {
            Name = "Not a card payment",
            Amount = 0m,
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = other.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(3),
            Frequency = "Monthly",
            IsActive = true,
            UseDynamicAmount = true,
            DynamicAmountType = "StatementBalance"
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();

        var resolved = await _resolver.ResolveAsync(transfer);

        Assert.False(resolved.IsResolved);
        Assert.Null(resolved.ResolvedNextAmount);
        Assert.Null(resolved.ResolvedNextDate);
        Assert.Equal("Statement balance", resolved.ModeLabel);
        Assert.Equal("Statement balance", resolved.DisplayText);
    }

    [Fact]
    public async Task FixedTransfer_IsNotResolved()
    {
        var checking = await CreateCheckingAsync();
        var savings = (SavingsAccount)await _accountService.CreateAccountAsync(new SavingsAccount { Name = "Savings", Balance = 100m });
        var category = await CreateCategoryAsync();
        var transfer = new Transfer
        {
            Name = "To savings",
            Amount = 50m,
            CategoryId = category.Id,
            FromAccountId = checking.Id,
            ToAccountId = savings.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(2),
            Frequency = "Monthly",
            IsActive = true,
            UseDynamicAmount = false
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();

        var resolved = await _resolver.ResolveAsync(transfer);

        Assert.False(resolved.IsDynamic);
        Assert.Null(resolved.ResolvedNextAmount);
        Assert.Equal("", resolved.DisplayText);
    }

    private async Task<(CheckingAccount Checking, CreditCardAccount Card, Category Category)> SeedCardAsync(
        decimal currentDebt,
        decimal statement)
    {
        var checking = await CreateCheckingAsync();
        var card = (CreditCardAccount)await _accountService.CreateAccountAsync(new CreditCardAccount
        {
            Name = "Visa",
            CreditLimit = 8000m,
            CurrentBalance = currentDebt,
            StatementBalance = statement,
            Balance = 8000m - currentDebt,
            StatementDay = 20,
            PaymentDate = 15
        });
        var category = await CreateCategoryAsync();
        return (checking, card, category);
    }

    private async Task<Transfer> AddDynamicAsync(
        int categoryId,
        int fromId,
        int toId,
        string type,
        DateTime start,
        string name = "Card payment")
    {
        var transfer = new Transfer
        {
            Name = name,
            Amount = 0m,
            CategoryId = categoryId,
            FromAccountId = fromId,
            ToAccountId = toId,
            StartDate = start,
            Frequency = "Monthly",
            IsActive = true,
            UseDynamicAmount = true,
            DynamicAmountType = type
        };
        await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return transfer;
    }

    private async Task<CheckingAccount> CreateCheckingAsync(string name = "Checking") =>
        (CheckingAccount)await _accountService.CreateAccountAsync(new CheckingAccount { Name = name, Balance = 8000m });

    private async Task<Category> CreateCategoryAsync() =>
        await _categoryService.CreateCategoryAsync(new Category { Name = "Cards", Type = CategoryType.Exempt, Color = "#000" });
}
