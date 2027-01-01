using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ApiKeyService : IApiKeyService
{
    /// <summary>Authentication writes <c>LastUsedAt</c> at most this often.</summary>
    public static readonly TimeSpan LastUsedWriteInterval = TimeSpan.FromMinutes(1);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IApiKeyUserLookup _users;
    private readonly IAuditLog _audit;

    public ApiKeyService(IUnitOfWork unitOfWork, IApiKeyUserLookup users, IAuditLog audit)
    {
        _unitOfWork = unitOfWork;
        _users = users;
        _audit = audit;
    }

    public async Task<CreatedApiKeyDto> CreateAsync(string createdByUserId, int workspaceId, string name, string? scope = null)
    {
        if (string.IsNullOrWhiteSpace(createdByUserId))
            throw new ArgumentException("User id is required.", nameof(createdByUserId));
        if (workspaceId <= 0)
            throw new ArgumentException("Workspace id is required.", nameof(workspaceId));

        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw new ArgumentException("API key name is required.", nameof(name));
        if (trimmed.Length > 100)
            throw new ArgumentException("API key name must be 100 characters or fewer.", nameof(name));

        var actor = await _users.FindByIdAsync(createdByUserId);
        if (actor == null)
            throw new InvalidOperationException("User was not found.");

        var workspace = await _users.FindWorkspaceAsync(workspaceId);
        if (workspace == null)
            throw new InvalidOperationException("Workspace was not found.");

        if (!CanManage(actor, workspaceId))
            throw new UnauthorizedAccessException(
                "Only a system admin, or the owner of this workspace, can create API keys.");

        return await IssueAsync(createdByUserId, workspace.Id, trimmed, ApiKeyScopes.Normalize(scope), writeAlways: false);
    }

    private async Task<CreatedApiKeyDto> IssueAsync(
        string createdByUserId,
        int workspaceId,
        string name,
        string scope,
        bool writeAlways)
    {
        var plaintext = ApiKeySecrets.GeneratePlaintext();
        var entity = new ApiKey
        {
            UserId = createdByUserId,
            CreatedByUserId = createdByUserId,
            WorkspaceId = workspaceId,
            Name = name,
            KeyPrefix = ApiKeySecrets.DisplayPrefix(plaintext),
            KeyHash = ApiKeySecrets.Hash(plaintext),
            CreatedDate = DateTime.UtcNow,
            Scope = scope
        };

        await _unitOfWork.ApiKeys.AddAsync(entity);
        await _unitOfWork.SaveChangesAsync();

        var entry = new AuditEntry
        {
            EventType = AuditEventTypes.ApiKeyCreated,
            WorkspaceId = workspaceId,
            ActorUserId = createdByUserId,
            ActorApiKeyId = entity.Id,
            Summary = scope == ApiKeyScopes.Agent ? "Agent API key created" : "API key created"
        };
        if (writeAlways)
            await _audit.WriteAlwaysAsync(entry);
        else
            await _audit.WriteAsync(entry);

        return new CreatedApiKeyDto(entity.Id, entity.Name, plaintext, entity.KeyPrefix, entity.CreatedDate, entity.Scope);
    }

    public async Task<IReadOnlyList<ApiKeySummaryDto>> ListForActorAsync(string actorUserId)
    {
        var actor = await _users.FindByIdAsync(actorUserId);
        if (actor == null)
            return [];

        if (actor.IsSystemAdmin)
            return await ToSummariesAsync((await _unitOfWork.ApiKeys.GetAllAsync()).ToList());

        if (actor.IsWorkspaceOwner)
            return await ListForWorkspaceAsync(actor.WorkspaceId);

        return [];
    }

    public async Task<IReadOnlyList<ApiKeySummaryDto>> ListForWorkspaceAsync(int workspaceId)
    {
        if (workspaceId <= 0)
            return [];

        var keys = (await _unitOfWork.ApiKeys.FindAsync(k => k.WorkspaceId == workspaceId)).ToList();
        return await ToSummariesAsync(keys);
    }

    public async Task<bool> RevokeAsync(int id, string actorUserId)
    {
        var key = await _unitOfWork.ApiKeys.GetByIdAsync(id);
        if (key == null)
            return false;

        var actor = await _users.FindByIdAsync(actorUserId);
        if (actor == null || !CanManage(actor, key.WorkspaceId))
            throw new UnauthorizedAccessException(
                "Only a system admin, or the owner of this workspace, can revoke API keys.");

        if (key.RevokedAt == null)
        {
            key.RevokedAt = DateTime.UtcNow;
            await _unitOfWork.ApiKeys.UpdateAsync(key);
            await _unitOfWork.SaveChangesAsync();
            await _audit.WriteAsync(new AuditEntry
            {
                EventType = AuditEventTypes.ApiKeyRevoked,
                WorkspaceId = key.WorkspaceId,
                ActorUserId = actorUserId,
                ActorApiKeyId = key.Id,
                Summary = "API key revoked"
            });
        }

        return true;
    }

    public async Task<AuthenticatedApiKey?> AuthenticateAsync(string plaintextKey)
    {
        if (string.IsNullOrWhiteSpace(plaintextKey) || plaintextKey.Length > ApiKeySecrets.MaxPlaintextLength)
            return null;

        var key = await _unitOfWork.ApiKeys.FindByHashAsync(ApiKeySecrets.Hash(plaintextKey.Trim()));
        if (key == null || key.RevokedAt != null || key.WorkspaceId <= 0)
            return null;

        var workspace = await _users.FindWorkspaceAsync(key.WorkspaceId);
        if (workspace == null || string.IsNullOrEmpty(workspace.OwnerUserId))
            return null;

        var owner = await _users.FindByIdAsync(workspace.OwnerUserId);
        if (owner == null || owner.IsLockedOut || owner.WorkspaceId != key.WorkspaceId)
            return null;

        await TouchLastUsedAsync(key);

        return new AuthenticatedApiKey(
            key.Id,
            owner.UserId,
            owner.UserName,
            key.WorkspaceId,
            workspace.Name,
            IsSystemAdmin: false,
            IsWorkspaceOwner: true,
            Scope: ApiKeyScopes.Normalize(key.Scope));
    }

    private async Task TouchLastUsedAsync(ApiKey key)
    {
        var now = DateTime.UtcNow;
        if (key.LastUsedAt is DateTime last && now - last < LastUsedWriteInterval)
            return;

        key.LastUsedAt = now;
        await _unitOfWork.ApiKeys.UpdateAsync(key);
        await _unitOfWork.SaveChangesAsync();
    }

    private static bool CanManage(ApiKeyUser actor, int workspaceId)
    {
        if (actor.IsSystemAdmin)
            return true;
        return actor.IsWorkspaceOwner && actor.WorkspaceId == workspaceId;
    }

    private async Task<IReadOnlyList<ApiKeySummaryDto>> ToSummariesAsync(IReadOnlyList<ApiKey> keys)
    {
        var users = new Dictionary<string, string?>();
        var workspaces = new Dictionary<int, string>();
        var results = new List<ApiKeySummaryDto>(keys.Count);
        foreach (var key in keys.OrderByDescending(k => k.CreatedDate))
        {
            if (!workspaces.TryGetValue(key.WorkspaceId, out var workspaceName))
            {
                workspaceName = (await _users.FindWorkspaceAsync(key.WorkspaceId))?.Name ?? "";
                workspaces[key.WorkspaceId] = workspaceName;
            }

            string? createdByName = null;
            if (!string.IsNullOrEmpty(key.CreatedByUserId))
            {
                if (!users.TryGetValue(key.CreatedByUserId, out createdByName))
                {
                    createdByName = (await _users.FindByIdAsync(key.CreatedByUserId))?.UserName;
                    users[key.CreatedByUserId] = createdByName;
                }
            }

            results.Add(new ApiKeySummaryDto(
                key.Id,
                key.WorkspaceId,
                workspaceName,
                key.CreatedByUserId,
                createdByName,
                key.Name,
                key.KeyPrefix,
                key.CreatedDate,
                key.LastUsedAt,
                key.RevokedAt,
                ApiKeyScopes.Normalize(key.Scope)));
        }

        return results;
    }
}
