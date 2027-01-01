using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Identity;

public class UserAdministrationService : IUserAdministrationService
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly BudgetDbContext _db;
    private readonly IWorkspaceContext _workspace;

    public UserAdministrationService(
        UserManager<ApplicationUser> users,
        BudgetDbContext db,
        IWorkspaceContext workspace)
    {
        _users = users;
        _db = db;
        _workspace = workspace;
    }

    public async Task<IReadOnlyList<UserListItem>> ListAllUsersAsync()
    {
        EnsureSystemAdmin();
        return await ProjectUsers(_users.Users);
    }

    public async Task<IReadOnlyList<UserListItem>> ListWorkspaceUsersAsync()
    {
        EnsureOwnerOrAdmin();
        var workspaceId = RequireWorkspace();
        return await ProjectUsers(_users.Users.Where(u => u.WorkspaceId == workspaceId));
    }

    public async Task<IReadOnlyList<WorkspaceOption>> ListWorkspacesAsync()
    {
        EnsureSystemAdmin();
        return await _db.Workspaces
            .OrderBy(w => w.Name)
            .Select(w => new WorkspaceOption { Id = w.Id, Name = w.Name })
            .ToListAsync();
    }

    public async Task CreateUserWithNewWorkspaceAsync(string userName, string password, string workspaceName)
    {
        EnsureSystemAdmin();
        userName = RequireName(userName);
        workspaceName = string.IsNullOrWhiteSpace(workspaceName) ? userName : workspaceName.Trim();

        var workspace = new Workspace { Name = workspaceName, CreatedDate = DateTime.UtcNow };
        _db.Workspaces.Add(workspace);
        await _db.SaveChangesAsync();

        _db.Categories.AddRange(DefaultWorkspaceCategories.Create(workspace.Id, DateTime.UtcNow));
        await _db.SaveChangesAsync();

        await CreateUserAsync(userName, password, workspace.Id, makeOwner: true);
    }

    public async Task AddUserToWorkspaceAsync(string userName, string password, int workspaceId)
    {
        if (!_workspace.IsSystemAdmin)
        {
            EnsureOwnerOrAdmin();
            if (workspaceId != RequireWorkspace())
                throw new UnauthorizedAccessException("You can only add users to your own workspace.");
        }

        var workspace = await _db.Workspaces.FindAsync(workspaceId)
            ?? throw new InvalidOperationException("Workspace not found.");

        await CreateUserAsync(RequireName(userName), password, workspace.Id, makeOwner: false);
    }

    public async Task ResetPasswordAsync(string userId, string newPassword)
    {
        EnsureSystemAdmin();
        var user = await RequireUser(userId);
        var token = await _users.GeneratePasswordResetTokenAsync(user);
        var result = await _users.ResetPasswordAsync(user, token, newPassword);
        ThrowIfFailed(result);
    }

    public async Task SetLockedOutAsync(string userId, bool lockedOut)
    {
        EnsureSystemAdmin();
        var user = await RequireUser(userId);
        if (user.IsSystemAdmin && lockedOut)
            throw new InvalidOperationException("Cannot lock the system admin.");

        await _users.SetLockoutEnabledAsync(user, true);
        var result = lockedOut
            ? await _users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddYears(100))
            : await _users.SetLockoutEndDateAsync(user, null);
        ThrowIfFailed(result);
        // Drop existing cookie sessions on the next security-stamp check.
        ThrowIfFailed(await _users.UpdateSecurityStampAsync(user));
    }

    private async Task CreateUserAsync(string userName, string password, int workspaceId, bool makeOwner)
    {
        if (await _users.FindByNameAsync(userName) != null)
            throw new InvalidOperationException($"Username '{userName}' is already taken.");

        var user = new ApplicationUser
        {
            UserName = userName,
            WorkspaceId = workspaceId
        };
        var result = await _users.CreateAsync(user, password);
        ThrowIfFailed(result);

        if (makeOwner)
        {
            var workspace = await _db.Workspaces.FindAsync(workspaceId)
                ?? throw new InvalidOperationException("Workspace not found.");
            workspace.OwnerUserId = user.Id;
            await _db.SaveChangesAsync();
        }
    }

    private async Task<List<UserListItem>> ProjectUsers(IQueryable<ApplicationUser> query)
    {
        var users = await query.OrderBy(u => u.UserName).ToListAsync();
        var workspaceIds = users.Select(u => u.WorkspaceId).Distinct().ToList();
        var workspaces = await _db.Workspaces
            .Where(w => workspaceIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id);

        var items = new List<UserListItem>();
        foreach (var user in users)
        {
            workspaces.TryGetValue(user.WorkspaceId, out var ws);
            items.Add(new UserListItem
            {
                Id = user.Id,
                UserName = user.UserName ?? "",
                WorkspaceId = user.WorkspaceId,
                WorkspaceName = ws?.Name ?? "",
                IsOwner = ws?.OwnerUserId == user.Id,
                IsSystemAdmin = user.IsSystemAdmin,
                IsLockedOut = await _users.IsLockedOutAsync(user)
            });
        }

        return items;
    }

    private async Task<ApplicationUser> RequireUser(string userId)
    {
        return await _users.FindByIdAsync(userId)
            ?? throw new InvalidOperationException("User not found.");
    }

    private void EnsureSystemAdmin()
    {
        if (!_workspace.IsSystemAdmin)
            throw new UnauthorizedAccessException("System admin only.");
    }

    private void EnsureOwnerOrAdmin()
    {
        if (!_workspace.IsSystemAdmin && !_workspace.IsWorkspaceOwner)
            throw new UnauthorizedAccessException("Workspace owner or system admin only.");
    }

    private int RequireWorkspace()
    {
        return _workspace.WorkspaceId
            ?? throw new InvalidOperationException("No workspace in context.");
    }

    private static string RequireName(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
            throw new InvalidOperationException("Username is required.");
        return userName.Trim();
    }

    private static void ThrowIfFailed(IdentityResult result)
    {
        if (result.Succeeded)
            return;
        var message = string.Join(" ", result.Errors.Select(e => e.Description));
        throw new InvalidOperationException(message);
    }
}
