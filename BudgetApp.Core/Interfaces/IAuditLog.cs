namespace BudgetApp.Core.Interfaces;

public sealed class AuditEntry
{
    public required string EventType { get; init; }
    public int? WorkspaceId { get; init; }
    public string? ActorUserId { get; init; }
    public int? ActorApiKeyId { get; init; }
    public required string Summary { get; init; }
    public string? MetadataJson { get; init; }
    public string? IpAddress { get; init; }
}

public sealed class AuditEventRecord
{
    public long Id { get; init; }
    public DateTime OccurredUtc { get; init; }
    public string EventType { get; init; } = "";
    public int? WorkspaceId { get; init; }
    public string? ActorUserId { get; init; }
    public int? ActorApiKeyId { get; init; }
    public string Summary { get; init; } = "";
    public string? MetadataJson { get; init; }
}

public interface IAuditLog
{
    /// <summary>
    /// Writes one row when SaaS mode is on. Does nothing when it is off, so
    /// personal use does not grow the table.
    /// </summary>
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes one row even when SaaS mode is off. Used for agent-key actions and
    /// the device-approval flow so the owner can review them.
    /// </summary>
    Task WriteAlwaysAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Newest first. Workspace-scoped. Summaries never include secrets.</summary>
    Task<IReadOnlyList<AuditEventRecord>> ListForWorkspaceAsync(
        int workspaceId,
        int limit = 200,
        CancellationToken cancellationToken = default);
}
