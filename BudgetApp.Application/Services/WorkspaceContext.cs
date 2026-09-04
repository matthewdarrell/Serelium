using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// Scoped per Blazor circuit. Populated from auth claims after login (see WorkspaceGate).
/// Tests call <see cref="Set"/> directly.
/// </summary>
public class WorkspaceContext : IWorkspaceContext
{
    public int? WorkspaceId { get; private set; }
    public string? UserId { get; private set; }
    public bool IsSystemAdmin { get; private set; }
    public bool IsWorkspaceOwner { get; private set; }

    public void Set(int workspaceId, string userId, bool isSystemAdmin, bool isWorkspaceOwner)
    {
        WorkspaceId = workspaceId;
        UserId = userId;
        IsSystemAdmin = isSystemAdmin;
        IsWorkspaceOwner = isWorkspaceOwner;
    }

    public void Clear()
    {
        WorkspaceId = null;
        UserId = null;
        IsSystemAdmin = false;
        IsWorkspaceOwner = false;
    }
}
