using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class TransferRepository : Repository<Transfer>, ITransferRepository
{
    public TransferRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Transfer>> GetActiveTransfersAsync()
    {
        var transfers = await _dbSet
            .Where(t => t.IsActive)
            .ToListAsync();

        // Sort by calculated NextDueDate in memory
        return transfers.OrderBy(t => t.NextDueDate);
    }

    public async Task<IEnumerable<Transfer>> GetUpcomingTransfersAsync(int daysAhead = 30)
    {
        var targetDate = DateTime.Today.AddDays(daysAhead);

        var transfers = await _dbSet
            .Where(t => t.IsActive)
            .ToListAsync();

        // Filter and sort by calculated NextDueDate in memory
        return transfers
            .Where(t => t.NextDueDate <= targetDate)
            .OrderBy(t => t.NextDueDate);
    }

    public async Task<IEnumerable<Transfer>> GetTransfersByAccountAsync(int accountId)
    {
        var transfers = await _dbSet
            .Where(t => t.IsActive && (t.FromAccountId == accountId || t.ToAccountId == accountId))
            .ToListAsync();

        // Sort by calculated NextDueDate in memory
        return transfers.OrderBy(t => t.NextDueDate);
    }

    public async Task<Transfer?> GetTransferWithTransactionsAsync(int transferId)
    {
        return await _dbSet
            .Include(t => t.Transactions)
            .FirstOrDefaultAsync(t => t.Id == transferId);
    }
}
