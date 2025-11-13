using BudgetApp.Core.Entities.Plaid;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class AccountPlaidMappingRepository : Repository<AccountPlaidMapping>, IAccountPlaidMappingRepository
{
    public AccountPlaidMappingRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<AccountPlaidMapping?> GetByAccountIdAsync(int accountId)
    {
        return await _context.AccountPlaidMappings
            .Include(m => m.Account)
            .Include(m => m.PlaidAccount)
                .ThenInclude(pa => pa.PlaidItem)
            .FirstOrDefaultAsync(m => m.AccountId == accountId && m.IsActive);
    }

    public async Task<AccountPlaidMapping?> GetByPlaidAccountIdAsync(int plaidAccountId)
    {
        return await _context.AccountPlaidMappings
            .Include(m => m.Account)
            .Include(m => m.PlaidAccount)
                .ThenInclude(pa => pa.PlaidItem)
            .FirstOrDefaultAsync(m => m.PlaidAccountId == plaidAccountId && m.IsActive);
    }

    public async Task<IEnumerable<AccountPlaidMapping>> GetAllActiveAsync()
    {
        return await _context.AccountPlaidMappings
            .Include(m => m.Account)
            .Include(m => m.PlaidAccount)
                .ThenInclude(pa => pa.PlaidItem)
            .Where(m => m.IsActive && m.AutoSyncEnabled)
            .ToListAsync();
    }
}
