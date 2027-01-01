using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

public interface IApiKeyService
{
    /// <summary>
    /// Creates a key for <paramref name="workspaceId"/>.
    /// System admins may target any workspace. A workspace owner may target only their own.
    /// Anyone else is rejected.
    /// </summary>
    Task<CreatedApiKeyDto> CreateAsync(string createdByUserId, int workspaceId, string name, string? scope = null);

    /// <summary>
    /// Keys visible on the signed-in page. System admins see every workspace.
    /// Owners see their workspace. Members see none.
    /// </summary>
    Task<IReadOnlyList<ApiKeySummaryDto>> ListForActorAsync(string actorUserId);

    /// <summary>Keys for one workspace. Used by the API, which never lists other workspaces.</summary>
    Task<IReadOnlyList<ApiKeySummaryDto>> ListForWorkspaceAsync(int workspaceId);

    /// <summary>
    /// Revokes a key. System admins may revoke any key. An owner may revoke keys
    /// for their own workspace. Returns false when the key does not exist.
    /// Throws <see cref="UnauthorizedAccessException"/> when the actor may not revoke it.
    /// </summary>
    Task<bool> RevokeAsync(int id, string actorUserId);

    /// <summary>
    /// Resolves a plaintext key to the current owner of the key's workspace.
    /// Revoked, unknown, and unusable keys return null.
    /// <c>LastUsedAt</c> is written at most once a minute.
    /// </summary>
    Task<AuthenticatedApiKey?> AuthenticateAsync(string plaintextKey);
}
