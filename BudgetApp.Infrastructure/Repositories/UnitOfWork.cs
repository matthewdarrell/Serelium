using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

[assembly: InternalsVisibleTo("BudgetApp.Tests")]

namespace BudgetApp.Infrastructure.Repositories;

public class UnitOfWork : IUnitOfWork
{
    private readonly BudgetDbContext _context;
    private IDbContextTransaction? _transaction;
    private readonly bool _ownsContext = true;

    public UnitOfWork(IDbContextFactory<BudgetDbContext> contextFactory, IPlanContextService planContext)
    {
        _context = contextFactory.CreateDbContext();

        // Set the plan context filter for this UnitOfWork instance
        // No event subscription needed - UnitOfWork is created fresh for each request
        _context.SetPlanContext(planContext.ActivePlanId);

        InitializeRepositories();
    }

    /// <summary>
    /// Constructor for testing - accepts a BudgetDbContext directly with no plan context (real budget)
    /// </summary>
    internal UnitOfWork(BudgetDbContext context)
    {
        _context = context;
        _ownsContext = false;

        InitializeRepositories();
    }

    private void InitializeRepositories()
    {
        Accounts = new AccountRepository(_context);
        Categories = new CategoryRepository(_context);
        Expenses = new ExpenseRepository(_context);
        Incomes = new IncomeRepository(_context);
        Transfers = new TransferRepository(_context);
        Transactions = new TransactionRepository(_context);
        RecurringItemExceptions = new RecurringItemExceptionRepository(_context);
        BudgetPlans = new BudgetPlanRepository(_context);
        PlaidItems = new PlaidItemRepository(_context);
        PlaidAccounts = new PlaidAccountRepository(_context);
        AccountPlaidMappings = new AccountPlaidMappingRepository(_context);
    }

    public IAccountRepository Accounts { get; private set; } = null!;
    public ICategoryRepository Categories { get; private set; } = null!;
    public IExpenseRepository Expenses { get; private set; } = null!;
    public IIncomeRepository Incomes { get; private set; } = null!;
    public ITransferRepository Transfers { get; private set; } = null!;
    public ITransactionRepository Transactions { get; private set; } = null!;
    public IRecurringItemExceptionRepository RecurringItemExceptions { get; private set; } = null!;
    public IBudgetPlanRepository BudgetPlans { get; private set; } = null!;
    public IPlaidItemRepository PlaidItems { get; private set; } = null!;
    public IPlaidAccountRepository PlaidAccounts { get; private set; } = null!;
    public IAccountPlaidMappingRepository AccountPlaidMappings { get; private set; } = null!;

    public async Task<int> SaveChangesAsync()
    {
        return await _context.SaveChangesAsync();
    }

    public async Task BeginTransactionAsync()
    {
        _transaction = await _context.Database.BeginTransactionAsync();
    }

    public async Task CommitTransactionAsync()
    {
        if (_transaction != null)
        {
            await _transaction.CommitAsync();
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async Task RollbackTransactionAsync()
    {
        if (_transaction != null)
        {
            await _transaction.RollbackAsync();
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public void Dispose()
    {
        _transaction?.Dispose();
        if (_ownsContext)
        {
            _context.Dispose();
        }
    }
}
