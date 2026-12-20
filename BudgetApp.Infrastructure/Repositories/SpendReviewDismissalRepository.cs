using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class SpendReviewDismissalRepository : Repository<SpendReviewDismissal>, ISpendReviewDismissalRepository
{
    public SpendReviewDismissalRepository(BudgetDbContext context) : base(context)
    {
    }

    /// <summary>
    /// FirstOrDefault so the workspace query filter applies. FindAsync would ignore it.
    /// </summary>
    public override Task<SpendReviewDismissal?> GetByIdAsync(int id) =>
        _dbSet.FirstOrDefaultAsync(item => item.Id == id);

    public Task<SpendReviewDismissal?> FindByKindAndKeyAsync(string kind, string targetKey) =>
        _dbSet.FirstOrDefaultAsync(item => item.Kind == kind && item.TargetKey == targetKey);
}
