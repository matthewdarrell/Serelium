using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class FeedbackRepository : Repository<FeedbackItem>, IFeedbackRepository
{
    public FeedbackRepository(BudgetDbContext context) : base(context)
    {
    }

    /// <summary>
    /// FirstOrDefault so the workspace query filter applies. FindAsync would ignore it.
    /// </summary>
    public override Task<FeedbackItem?> GetByIdAsync(int id) =>
        _dbSet.FirstOrDefaultAsync(item => item.Id == id);

    public async Task<IReadOnlyList<FeedbackAdminRow>> ListAcrossWorkspacesAsync()
    {
        var rows = await _dbSet.IgnoreQueryFilters()
            .OrderByDescending(item => item.CreatedUtc)
            .ThenByDescending(item => item.Id)
            .ToListAsync();

        var names = await _context.Workspaces.AsNoTracking()
            .ToDictionaryAsync(workspace => workspace.Id, workspace => workspace.Name);

        return rows.Select(item => new FeedbackAdminRow
        {
            Item = item,
            WorkspaceName = names.TryGetValue(item.WorkspaceId, out var name) ? name : ""
        }).ToList();
    }

    public Task<FeedbackItem?> FindAcrossWorkspacesAsync(int id) =>
        _dbSet.IgnoreQueryFilters().FirstOrDefaultAsync(item => item.Id == id);
}
