namespace BudgetApp.Application.DTOs;

/// <summary>Returned once, from create. <see cref="PlaintextKey"/> is not stored.</summary>
public sealed record CreatedApiKeyDto(
    int Id,
    string Name,
    string PlaintextKey,
    string KeyPrefix,
    DateTime CreatedDate);

public sealed record ApiKeySummaryDto(
    int Id,
    string UserId,
    string? UserName,
    string Name,
    string KeyPrefix,
    DateTime CreatedDate,
    DateTime? LastUsedAt,
    DateTime? RevokedAt);

public sealed record AuthenticatedApiKey(
    int ApiKeyId,
    string UserId,
    string UserName,
    int WorkspaceId,
    bool IsSystemAdmin,
    bool IsWorkspaceOwner);
