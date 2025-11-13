using BudgetApp.Core.Entities.Plaid;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class PlaidItemRepository : Repository<PlaidItem>, IPlaidItemRepository
{
    public PlaidItemRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<PlaidItem?> GetByItemIdAsync(string itemId)
    {
        return await _context.PlaidItems
            .Include(i => i.PlaidAccounts)
            .FirstOrDefaultAsync(i => i.ItemId == itemId && i.IsActive);
    }

    public async Task<IEnumerable<PlaidItem>> GetActiveItemsAsync()
    {
        return await _context.PlaidItems
            .Include(i => i.PlaidAccounts)
            .Where(i => i.IsActive)
            .ToListAsync();
    }
}
