using BudgetApp.Core.Entities.Plaid;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class PlaidAccountRepository : Repository<PlaidAccount>, IPlaidAccountRepository
{
    public PlaidAccountRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<PlaidAccount?> GetByPlaidAccountIdAsync(string plaidAccountId)
    {
        return await _context.PlaidAccounts
            .Include(a => a.PlaidItem)
            .Include(a => a.AccountMappings)
            .FirstOrDefaultAsync(a => a.PlaidAccountId == plaidAccountId && a.IsActive);
    }

    public async Task<IEnumerable<PlaidAccount>> GetByPlaidItemIdAsync(int plaidItemId)
    {
        return await _context.PlaidAccounts
            .Include(a => a.AccountMappings)
            .Where(a => a.PlaidItemId == plaidItemId && a.IsActive)
            .ToListAsync();
    }
}
