using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

public interface IApiKeyService
{
    Task<CreatedApiKeyDto> CreateAsync(string userId, string name);

    /// <summary>Keys the caller is allowed to see: their own, or every user when they are a system admin.</summary>
    Task<IReadOnlyList<ApiKeySummaryDto>> ListVisibleAsync(string userId, bool isSystemAdmin);

    /// <summary>
    /// Revokes a key. Non-admins can revoke only their own keys.
    /// Returns false when the key does not exist or is not visible to the caller.
    /// </summary>
    Task<bool> RevokeAsync(int id, string userId, bool isSystemAdmin);

    /// <summary>
    /// Resolves a plaintext key to its user. Revoked, unknown, and locked-out keys return null.
    /// Updates <c>LastUsedAt</c> on success.
    /// </summary>
    Task<AuthenticatedApiKey?> AuthenticateAsync(string plaintextKey);
}
