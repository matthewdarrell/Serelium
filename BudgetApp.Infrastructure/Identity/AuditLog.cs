using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Identity;

public class AuditLog : IAuditLog
{
    private readonly IOptions<SaasOptions> _options;
    private readonly IDbContextFactory<BudgetDbContext> _contexts;

    public AuditLog(IOptions<SaasOptions> options, IDbContextFactory<BudgetDbContext> contexts)
    {
        _options = options;
        _contexts = contexts;
    }

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (!_options.Value.Enabled)
            return Task.CompletedTask;
        return PersistAsync(entry, cancellationToken);
    }

    public Task WriteAlwaysAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
        PersistAsync(entry, cancellationToken);

    public async Task<IReadOnlyList<AuditEventRecord>> ListForWorkspaceAsync(
        int workspaceId,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId <= 0)
            return [];

        var take = Math.Clamp(limit, 1, 500);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.AuditEvents.AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId)
            .OrderByDescending(item => item.OccurredUtc)
            .ThenByDescending(item => item.Id)
            .Take(take)
            .Select(item => new AuditEventRecord
            {
                Id = item.Id,
                OccurredUtc = item.OccurredUtc,
                EventType = item.EventType,
                WorkspaceId = item.WorkspaceId,
                ActorUserId = item.ActorUserId,
                ActorApiKeyId = item.ActorApiKeyId,
                Summary = item.Summary,
                MetadataJson = item.MetadataJson
            })
            .ToListAsync(cancellationToken);
    }

    private async Task PersistAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        var summary = entry.Summary ?? string.Empty;
        if (summary.Length > 500)
            summary = summary[..500];

        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        db.AuditEvents.Add(new AuditEvent
        {
            OccurredUtc = DateTime.UtcNow,
            EventType = Truncate(entry.EventType, 64),
            WorkspaceId = entry.WorkspaceId,
            ActorUserId = TruncateOptional(entry.ActorUserId, 450),
            ActorApiKeyId = entry.ActorApiKeyId,
            Summary = summary,
            MetadataJson = TruncateOptional(entry.MetadataJson, 2000),
            IpAddress = TruncateOptional(entry.IpAddress, 64)
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return value.Length <= max ? value : value[..max];
    }

    private static string? TruncateOptional(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        return value.Length <= max ? value : value[..max];
    }
}
