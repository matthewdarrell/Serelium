using Microsoft.EntityFrameworkCore.Storage;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class UnitOfWork : IUnitOfWork
{
    private readonly BudgetDbContext _context;
    private IDbContextTransaction? _transaction;

    public UnitOfWork(BudgetDbContext context)
    {
        _context = context;
        Accounts = new AccountRepository(_context);
        Categories = new CategoryRepository(_context);
        Expenses = new ExpenseRepository(_context);
        Incomes = new IncomeRepository(_context);
        Transfers = new TransferRepository(_context);
        Transactions = new TransactionRepository(_context);
        RecurringItemExceptions = new RecurringItemExceptionRepository(_context);
        PlaidItems = new PlaidItemRepository(_context);
        PlaidAccounts = new PlaidAccountRepository(_context);
        AccountPlaidMappings = new AccountPlaidMappingRepository(_context);
    }

    public IAccountRepository Accounts { get; }
    public ICategoryRepository Categories { get; }
    public IExpenseRepository Expenses { get; }
    public IIncomeRepository Incomes { get; }
    public ITransferRepository Transfers { get; }
    public ITransactionRepository Transactions { get; }
    public IRecurringItemExceptionRepository RecurringItemExceptions { get; }
    public IPlaidItemRepository PlaidItems { get; }
    public IPlaidAccountRepository PlaidAccounts { get; }
    public IAccountPlaidMappingRepository AccountPlaidMappings { get; }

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
        _context.Dispose();
    }
}
