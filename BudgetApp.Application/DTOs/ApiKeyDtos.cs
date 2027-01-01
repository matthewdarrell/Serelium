namespace BudgetApp.Application.DTOs;

/// <summary>Returned once, from create. <see cref="PlaintextKey"/> is not stored.</summary>
public sealed record CreatedApiKeyDto(
    int Id,
    string Name,
    string PlaintextKey,
    string KeyPrefix,
    DateTime CreatedDate,
    string Scope = "Owner");

public sealed record ApiKeySummaryDto(
    int Id,
    int WorkspaceId,
    string WorkspaceName,
    string? CreatedByUserId,
    string? CreatedByUserName,
    string Name,
    string KeyPrefix,
    DateTime CreatedDate,
    DateTime? LastUsedAt,
    DateTime? RevokedAt,
    string Scope = "Owner");

/// <summary>
/// Principal for one request. <see cref="UserId"/> is the workspace's current owner,
/// not necessarily the key's creator. <see cref="IsSystemAdmin"/> is always false:
/// a key never receives cross-workspace admin rights.
/// </summary>
public sealed record AuthenticatedApiKey(
    int ApiKeyId,
    string UserId,
    string UserName,
    int WorkspaceId,
    string WorkspaceName,
    bool IsSystemAdmin,
    bool IsWorkspaceOwner,
    string Scope = "Owner");
