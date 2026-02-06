using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class RecurringItemExceptionRepository : Repository<RecurringItemException>, IRecurringItemExceptionRepository
{
    public RecurringItemExceptionRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<RecurringItemException>> GetExceptionsByItemAsync(string itemType, int itemId)
    {
        return await _context.RecurringItemExceptions
            .Where(e => e.ItemType == itemType && e.ItemId == itemId && e.IsActive)
            .OrderBy(e => e.SkipDate)
            .ToListAsync();
    }

    public async Task<RecurringItemException?> GetExceptionAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null)
    {
        return await _context.RecurringItemExceptions
            .FirstOrDefaultAsync(e => e.ItemType == itemType
                && e.ItemId == itemId
                && e.SkipDate.Date == skipDate.Date
                && e.AccountId == accountId
                && e.IsActive);
    }

    public async Task<IEnumerable<RecurringItemException>> GetActiveExceptionsAsync()
    {
        return await _context.RecurringItemExceptions
            .Where(e => e.IsActive)
            .OrderBy(e => e.ItemType)
            .ThenBy(e => e.ItemId)
            .ThenBy(e => e.SkipDate)
            .ToListAsync();
    }
}
