namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Circuit/request workspace for the signed-in user. Fail-closed: a null
/// <see cref="WorkspaceId"/> means query filters return no tenant rows.
/// </summary>
public interface IWorkspaceContext
{
    int? WorkspaceId { get; }
    string? UserId { get; }
    bool IsSystemAdmin { get; }
    bool IsWorkspaceOwner { get; }

    void Set(int workspaceId, string userId, bool isSystemAdmin, bool isWorkspaceOwner);
    void Clear();
}
