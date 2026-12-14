namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Read-only view of the Identity user an API key acts as.
/// Implemented in Infrastructure so Application does not reference Identity.
/// </summary>
public sealed record ApiKeyUser(
    string UserId,
    string UserName,
    int WorkspaceId,
    bool IsSystemAdmin,
    bool IsWorkspaceOwner,
    bool IsLockedOut);

public sealed record ApiKeyWorkspace(int Id, string Name, string? OwnerUserId);

public interface IApiKeyUserLookup
{
    Task<ApiKeyUser?> FindByIdAsync(string userId);

    Task<ApiKeyWorkspace?> FindWorkspaceAsync(int workspaceId);
}
