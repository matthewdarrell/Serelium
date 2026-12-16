using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

[assembly: InternalsVisibleTo("BudgetApp.Tests")]

namespace BudgetApp.Infrastructure.Repositories;

public class UnitOfWork : IUnitOfWork
{
    private readonly BudgetDbContext _context;
    private IDbContextTransaction? _transaction;
    private readonly bool _ownsContext = true;
    private readonly IOptions<SaasOptions>? _saas;
    private readonly IEntitlementService? _entitlements;

    public UnitOfWork(
        IDbContextFactory<BudgetDbContext> contextFactory,
        IPlanContextService planContext,
        IWorkspaceContext workspaceContext,
        IOptions<SaasOptions> saas,
        IEntitlementService entitlements)
    {
        _context = contextFactory.CreateDbContext();
        _saas = saas;
        _entitlements = entitlements;

        // Set the plan context filter for this UnitOfWork instance
        // No event subscription needed - UnitOfWork is created fresh for each request
        _context.SetPlanContext(planContext.ActivePlanId);
        _context.SetWorkspaceContext(workspaceContext.WorkspaceId);

        InitializeRepositories();
    }

    /// <summary>
    /// Constructor for testing - accepts a BudgetDbContext directly with no plan context (real budget).
    /// Seeds a default workspace and fail-closed filter if the context has none yet.
    /// </summary>
    internal UnitOfWork(BudgetDbContext context)
    {
        _context = context;
        _ownsContext = false;
        EnsureDefaultWorkspace();

        InitializeRepositories();
    }

    /// <summary>Testing: pin an existing workspace without seeding.</summary>
    internal UnitOfWork(BudgetDbContext context, int workspaceId)
    {
        _context = context;
        _ownsContext = false;
        _context.SetWorkspaceContext(workspaceId);

        InitializeRepositories();
    }

    /// <summary>Testing: the production write gate, with the workspace already pinned.</summary>
    internal UnitOfWork(BudgetDbContext context, int workspaceId, IOptions<SaasOptions> saas, IEntitlementService entitlements)
    {
        _context = context;
        _ownsContext = false;
        _saas = saas;
        _entitlements = entitlements;
        _context.SetWorkspaceContext(workspaceId);
        InitializeRepositories();
    }

    private void EnsureDefaultWorkspace()
    {
        if (_context.CurrentWorkspaceId != null)
            return;

        var existing = _context.Workspaces.AsNoTracking().FirstOrDefault();
        if (existing == null)
        {
            existing = new Workspace { Name = "Test", CreatedDate = DateTime.UtcNow };
            _context.Workspaces.Add(existing);
            _context.SaveChanges();
        }

        _context.SetWorkspaceContext(existing.Id);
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
        ExpenseOverrides = new Repository<ExpenseOverride>(_context);
        IncomeOverrides = new Repository<IncomeOverride>(_context);
        TransferOverrides = new Repository<TransferOverride>(_context);
        AccountOverrides = new Repository<AccountOverride>(_context);
        HouseholdMembers = new HouseholdMemberRepository(_context);
        PantryItems = new PantryItemRepository(_context);
        Recipes = new RecipeRepository(_context);
        RecipeIngredients = new Repository<RecipeIngredient>(_context);
        PlaidItems = new PlaidItemRepository(_context);
        PlaidAccounts = new PlaidAccountRepository(_context);
        AccountPlaidMappings = new AccountPlaidMappingRepository(_context);
        ApiKeys = new ApiKeyRepository(_context);
        BankTransactions = new Repository<BankTransaction>(_context);
        TransactionMatches = new Repository<TransactionMatch>(_context);
        ExpenseAmountHistory = new Repository<ExpenseAmountHistory>(_context);
        FeedbackItems = new FeedbackRepository(_context);
    }

    public IAccountRepository Accounts { get; private set; } = null!;
    public ICategoryRepository Categories { get; private set; } = null!;
    public IExpenseRepository Expenses { get; private set; } = null!;
    public IIncomeRepository Incomes { get; private set; } = null!;
    public ITransferRepository Transfers { get; private set; } = null!;
    public ITransactionRepository Transactions { get; private set; } = null!;
    public IRecurringItemExceptionRepository RecurringItemExceptions { get; private set; } = null!;
    public IBudgetPlanRepository BudgetPlans { get; private set; } = null!;
    public IRepository<ExpenseOverride> ExpenseOverrides { get; private set; } = null!;
    public IRepository<IncomeOverride> IncomeOverrides { get; private set; } = null!;
    public IRepository<TransferOverride> TransferOverrides { get; private set; } = null!;
    public IRepository<AccountOverride> AccountOverrides { get; private set; } = null!;
    public IHouseholdMemberRepository HouseholdMembers { get; private set; } = null!;
    public IPantryItemRepository PantryItems { get; private set; } = null!;
    public IRecipeRepository Recipes { get; private set; } = null!;
    public IRepository<RecipeIngredient> RecipeIngredients { get; private set; } = null!;
    public IPlaidItemRepository PlaidItems { get; private set; } = null!;
    public IPlaidAccountRepository PlaidAccounts { get; private set; } = null!;
    public IAccountPlaidMappingRepository AccountPlaidMappings { get; private set; } = null!;
    public IApiKeyRepository ApiKeys { get; private set; } = null!;
    public IRepository<BankTransaction> BankTransactions { get; private set; } = null!;
    public IRepository<TransactionMatch> TransactionMatches { get; private set; } = null!;
    public IRepository<ExpenseAmountHistory> ExpenseAmountHistory { get; private set; } = null!;
    public IFeedbackRepository FeedbackItems { get; private set; } = null!;

    public async Task<int> SaveChangesAsync()
    {
        await EnsureWritesAllowedAsync();
        return await _context.SaveChangesAsync();
    }

    private async Task EnsureWritesAllowedAsync()
    {
        if (_saas == null || !_saas.Value.Enabled || _entitlements == null)
            return;
        if (await _entitlements.WritesAllowedAsync())
            return;

        var blocked = _context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Any(entry => !IsExempt(entry));
        if (blocked)
            throw new SubscriptionRequiredException();
    }

    private static bool IsExempt(EntityEntry entry)
    {
        if (entry.Entity is FeedbackItem or AuditEvent)
            return true;
        return entry.Entity is ApiKey && entry.State == EntityState.Modified;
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
