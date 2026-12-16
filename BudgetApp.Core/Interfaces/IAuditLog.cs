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

public interface IAuditLog
{
    /// <summary>
    /// Writes one row when SaaS mode is on. Does nothing when it is off, so
    /// personal use does not grow the table.
    /// </summary>
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}
