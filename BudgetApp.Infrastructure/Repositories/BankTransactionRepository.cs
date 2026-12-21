using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class BankTransactionRepository : Repository<BankTransaction>, IBankTransactionRepository
{
    public BankTransactionRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IReadOnlyList<BankTransaction>> GetInRangeAsync(
        DateOnly start,
        DateOnly end,
        int? accountId = null,
        bool postedOnly = false)
    {
        var query = _dbSet.AsNoTracking()
            .Where(t => t.PostedDate >= start && t.PostedDate <= end);
        if (accountId is int id)
            query = query.Where(t => t.AccountId == id);
        if (postedOnly)
            query = query.Where(t => !t.Pending);
        return await query.ToListAsync();
    }

    public async Task<DateOnly?> GetEarliestPostedDateAsync(int? accountId = null)
    {
        var query = _dbSet.AsNoTracking().AsQueryable();
        if (accountId is int id)
            query = query.Where(t => t.AccountId == id);
        return await query.Select(t => (DateOnly?)t.PostedDate).MinAsync();
    }
}
