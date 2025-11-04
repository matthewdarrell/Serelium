namespace BudgetApp.Core.Interfaces;

public interface IUnitOfWork : IDisposable
{
    IAccountRepository Accounts { get; }
    ICategoryRepository Categories { get; }
    IExpenseRepository Expenses { get; }
    IIncomeRepository Incomes { get; }
    ITransferRepository Transfers { get; }
    ITransactionRepository Transactions { get; }

    Task<int> SaveChangesAsync();
    Task BeginTransactionAsync();
    Task CommitTransactionAsync();
    Task RollbackTransactionAsync();
}
