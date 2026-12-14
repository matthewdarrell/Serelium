using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Identity;

public class ApiKeyUserLookup : IApiKeyUserLookup
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly BudgetDbContext _db;

    public ApiKeyUserLookup(UserManager<ApplicationUser> users, BudgetDbContext db)
    {
        _users = users;
        _db = db;
    }

    public async Task<ApiKeyUser?> FindByIdAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;

        var user = await _users.FindByIdAsync(userId);
        if (user == null)
            return null;

        var workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == user.WorkspaceId);
        var isOwner = workspace != null && workspace.OwnerUserId == user.Id;
        var locked = user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow;

        return new ApiKeyUser(
            user.Id,
            user.UserName ?? string.Empty,
            user.WorkspaceId,
            user.IsSystemAdmin,
            isOwner,
            locked);
    }

    public async Task<ApiKeyWorkspace?> FindWorkspaceAsync(int workspaceId)
    {
        if (workspaceId <= 0)
            return null;

        var workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId);
        if (workspace == null)
            return null;

        return new ApiKeyWorkspace(workspace.Id, workspace.Name, workspace.OwnerUserId);
    }
}
