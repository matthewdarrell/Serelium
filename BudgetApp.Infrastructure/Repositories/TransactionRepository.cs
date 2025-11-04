using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class TransactionRepository : Repository<Transaction>, ITransactionRepository
{
    public TransactionRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByAccountAsync(int accountId)
    {
        return await _dbSet
            .Where(t => t.AccountId == accountId)
            .OrderByDescending(t => t.TransactionDate)
            .ToListAsync();
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByDateRangeAsync(DateTime startDate, DateTime endDate)
    {
        return await _dbSet
            .Where(t => t.TransactionDate >= startDate && t.TransactionDate <= endDate)
            .OrderByDescending(t => t.TransactionDate)
            .ToListAsync();
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByCategoryAsync(string category)
    {
        // Note: This method signature still uses string for backwards compatibility
        // but it's not functional with the new Category entity system
        // TODO: Update callers to use CategoryId filtering instead
        return await _dbSet
            .OrderByDescending(t => t.TransactionDate)
            .ToListAsync();
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByTypeAsync(string transactionType)
    {
        return await _dbSet
            .Where(t => t.TransactionType == transactionType)
            .OrderByDescending(t => t.TransactionDate)
            .ToListAsync();
    }

    public async Task<decimal> GetTotalIncomeAsync(DateTime? startDate = null, DateTime? endDate = null)
    {
        var query = _dbSet.Where(t => t.TransactionType.ToLower() == "income");
        
        if (startDate.HasValue)
            query = query.Where(t => t.TransactionDate >= startDate.Value);
            
        if (endDate.HasValue)
            query = query.Where(t => t.TransactionDate <= endDate.Value);
            
        return await query.SumAsync(t => t.Amount);
    }

    public async Task<decimal> GetTotalExpensesAsync(DateTime? startDate = null, DateTime? endDate = null)
    {
        var query = _dbSet.Where(t => t.TransactionType.ToLower() == "expense");
        
        if (startDate.HasValue)
            query = query.Where(t => t.TransactionDate >= startDate.Value);
            
        if (endDate.HasValue)
            query = query.Where(t => t.TransactionDate <= endDate.Value);
            
        return await query.SumAsync(t => Math.Abs(t.Amount));
    }

    public async Task<IEnumerable<Transaction>> GetRecentTransactionsAsync(int count = 10)
    {
        return await _dbSet
            .OrderByDescending(t => t.TransactionDate)
            .Take(count)
            .ToListAsync();
    }

    public async Task DeleteByIdsAsync(List<int> ids)
    {
        var transactions = await _dbSet
            .Where(t => ids.Contains(t.Id))
            .ToListAsync();

        _dbSet.RemoveRange(transactions);
    }
}
