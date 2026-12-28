using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class AccountRepository : Repository<Account>, IAccountRepository
{
    public AccountRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Account>> GetActiveAccountsAsync()
    {
        return await _dbSet
            .Where(a => a.IsActive)
            .OrderBy(a => a.Name)
            .ToListAsync();
    }

    public async Task<Account?> GetAccountWithTransactionsAsync(int accountId)
    {
        return await _dbSet
            .Include(a => a.Transactions)
            .FirstOrDefaultAsync(a => a.Id == accountId);
    }

    public async Task<decimal> GetTotalBalanceAsync()
    {
        // Account.Balance is cash on a bank account, available credit on a card, and
        // negated principal on a loan. Net worth has to read CurrentBalance and LoanBalance.
        var accounts = await _dbSet
            .Where(a => a.IsActive)
            .ToListAsync();
        return PortfolioBalanceRules.FromAccounts(accounts).NetWorth;
    }

    public async Task<IEnumerable<T>> GetAccountsByTypeAsync<T>() where T : Account
    {
        return await _dbSet
            .OfType<T>()
            .Where(a => a.IsActive)
            .OrderBy(a => a.Name)
            .ToListAsync();
    }
}
