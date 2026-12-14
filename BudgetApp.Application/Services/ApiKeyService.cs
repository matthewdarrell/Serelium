using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ApiKeyService : IApiKeyService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IApiKeyUserLookup _users;

    public ApiKeyService(IUnitOfWork unitOfWork, IApiKeyUserLookup users)
    {
        _unitOfWork = unitOfWork;
        _users = users;
    }

    public async Task<CreatedApiKeyDto> CreateAsync(string userId, string name)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User id is required.", nameof(userId));

        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw new ArgumentException("API key name is required.", nameof(name));
        if (trimmed.Length > 100)
            throw new ArgumentException("API key name must be 100 characters or fewer.", nameof(name));

        var owner = await _users.FindByIdAsync(userId);
        if (owner == null)
            throw new InvalidOperationException("User was not found.");

        var plaintext = ApiKeySecrets.GeneratePlaintext();
        var entity = new ApiKey
        {
            UserId = userId,
            Name = trimmed,
            KeyPrefix = ApiKeySecrets.DisplayPrefix(plaintext),
            KeyHash = ApiKeySecrets.Hash(plaintext),
            CreatedDate = DateTime.UtcNow
        };

        await _unitOfWork.ApiKeys.AddAsync(entity);
        await _unitOfWork.SaveChangesAsync();

        return new CreatedApiKeyDto(entity.Id, entity.Name, plaintext, entity.KeyPrefix, entity.CreatedDate);
    }

    public async Task<IReadOnlyList<ApiKeySummaryDto>> ListVisibleAsync(string userId, bool isSystemAdmin)
    {
        var keys = isSystemAdmin
            ? (await _unitOfWork.ApiKeys.GetAllAsync()).ToList()
            : (await _unitOfWork.ApiKeys.FindAsync(k => k.UserId == userId)).ToList();

        return await ToSummariesAsync(keys);
    }

    public async Task<bool> RevokeAsync(int id, string userId, bool isSystemAdmin)
    {
        var key = await _unitOfWork.ApiKeys.GetByIdAsync(id);
        if (key == null)
            return false;
        if (!isSystemAdmin && key.UserId != userId)
            return false;

        if (key.RevokedAt == null)
        {
            key.RevokedAt = DateTime.UtcNow;
            await _unitOfWork.ApiKeys.UpdateAsync(key);
            await _unitOfWork.SaveChangesAsync();
        }

        return true;
    }

    public async Task<AuthenticatedApiKey?> AuthenticateAsync(string plaintextKey)
    {
        if (string.IsNullOrWhiteSpace(plaintextKey) || plaintextKey.Length > ApiKeySecrets.MaxPlaintextLength)
            return null;

        var key = await _unitOfWork.ApiKeys.FindByHashAsync(ApiKeySecrets.Hash(plaintextKey.Trim()));
        if (key == null || key.RevokedAt != null)
            return null;

        var user = await _users.FindByIdAsync(key.UserId);
        if (user == null || user.IsLockedOut || user.WorkspaceId <= 0)
            return null;

        key.LastUsedAt = DateTime.UtcNow;
        await _unitOfWork.ApiKeys.UpdateAsync(key);
        await _unitOfWork.SaveChangesAsync();

        return new AuthenticatedApiKey(
            key.Id,
            user.UserId,
            user.UserName,
            user.WorkspaceId,
            user.IsSystemAdmin,
            user.IsWorkspaceOwner);
    }

    private async Task<IReadOnlyList<ApiKeySummaryDto>> ToSummariesAsync(IReadOnlyList<ApiKey> keys)
    {
        var names = new Dictionary<string, string?>();
        var results = new List<ApiKeySummaryDto>(keys.Count);
        foreach (var key in keys.OrderByDescending(k => k.CreatedDate))
        {
            if (!names.TryGetValue(key.UserId, out var userName))
            {
                var user = await _users.FindByIdAsync(key.UserId);
                userName = user?.UserName;
                names[key.UserId] = userName;
            }

            results.Add(new ApiKeySummaryDto(
                key.Id,
                key.UserId,
                userName,
                key.Name,
                key.KeyPrefix,
                key.CreatedDate,
                key.LastUsedAt,
                key.RevokedAt));
        }

        return results;
    }
}
